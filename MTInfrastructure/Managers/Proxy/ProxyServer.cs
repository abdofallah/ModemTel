using Microsoft.Extensions.Logging;
using MTCore.Entities.Helpers;
using MTCore.Entities.Proxy;
using MTCore.Interfaces.Proxy;
using MTCore.Models.Proxy;
using System.Net;
using System.Net.Sockets;

namespace MTInfrastructure.Managers.Proxy
{
    public class ProxyTimings
    {
        public TimeSpan Handshake { get; set; } = TimeSpan.FromSeconds(15);
        public TimeSpan Connect { get; set; } = TimeSpan.FromSeconds(20);
        public TimeSpan ConnectAttempt { get; set; } = TimeSpan.FromSeconds(8);
        public TimeSpan Drain { get; set; } = TimeSpan.FromSeconds(2);
        public TimeSpan Monitor { get; set; } = TimeSpan.FromSeconds(5);
        public TimeSpan Period { get; set; } = TimeSpan.FromMinutes(5);
        public TimeSpan Stop { get; set; } = TimeSpan.FromSeconds(10);
        public TimeSpan? Idle { get; set; } = null;
    }

    public class ProxyServer
    {
        private readonly ProxyConfigData _config;
        private readonly IModemDataPath _dataPath;
        private readonly ProxyDataMeter _meter;
        private readonly Func<IPAddress, bool> _isModemAddress;
        private readonly ProxyTimings _timings;
        private readonly ILogger _logger;
        private readonly ProxyLogin _login;
        private readonly List<IPNetwork> _allowedClients;

        private readonly object _sync = new object();
        private readonly HashSet<Task> _connections = new HashSet<Task>();
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private CancellationTokenSource _session = new CancellationTokenSource();
        private Socket? _listener = null;
        private Task _acceptTask = Task.CompletedTask;
        private Task _monitorTask = Task.CompletedTask;
        private ProxyStateEnum _state = ProxyStateEnum.WaitingForData;
        private string? _code = ProxyCodes.NoConnection;
        private string? _message = "The modem's data connection is being checked";
        private bool _wasRefused = false;
        private DateTime? _startedAt = null;
        private ProxyDataAmount? _countersAtStart = null;

        public ProxyServer(ProxyConfigData config, IModemDataPath dataPath, ProxyDataMeter meter, Func<IPAddress, bool> isModemAddress, ProxyTimings timings, ILogger logger)
        {
            _config = config;
            _dataPath = dataPath;
            _meter = meter;
            _isModemAddress = isModemAddress;
            _timings = timings;
            _logger = logger;
            _login = new ProxyLogin(config.Username, config.PasswordHash);
            ProxyAddress.TryParseClients(config.AllowedClients, out _allowedClients);
        }

        public IPEndPoint? Endpoint => _listener?.LocalEndPoint as IPEndPoint;

        public async Task<FunctionReturnResult> Start()
        {
            var result = new FunctionReturnResult { Code = ProxyCodes.ListenFailed };

            if (!IPAddress.TryParse(_config.ListenAddress, out var address))
            {
                result.Message = "The listen address is not valid";
                return result;
            }
            if (!IPAddress.IsLoopback(address) && !_login.IsRequired)
            {
                result.Message = "A username and password are required on this address";
                return result;
            }

            var listener = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                if (OperatingSystem.IsWindows()) listener.ExclusiveAddressUse = true;
                listener.Bind(new IPEndPoint(address, _config.Port));
                listener.Listen();
            }
            catch (SocketException ex)
            {
                listener.Dispose();
                result.Message = ex.SocketErrorCode switch
                {
                    SocketError.AddressAlreadyInUse => $"Port {_config.Port} is already used by another program",
                    SocketError.AccessDenied => $"The system does not allow the use of port {_config.Port}",
                    SocketError.AddressNotAvailable => "This PC does not have the listen address",
                    _ => "The proxy could not start listening"
                };
                return result;
            }

            _listener = listener;
            _startedAt = DateTime.UtcNow;
            _countersAtStart = await _dataPath.ReadCounters(_stop.Token);
            await UpdateState();
            _acceptTask = Task.Run(AcceptConnections);
            _monitorTask = Task.Run(Monitor);
            return new FunctionReturnResult { Success = true };
        }

        public async Task Stop()
        {
            lock (_sync)
            {
                if (_stop.IsCancellationRequested) return;
                _stop.Cancel();
                _session.Cancel();
            }
            _listener?.Dispose();
            await Task.WhenAll(_acceptTask, _monitorTask);

            Task[] open;
            lock (_sync) open = _connections.ToArray();
            await Task.WhenAny(Task.WhenAll(open), Task.Delay(_timings.Stop));

            await _dataPath.Stop();
            await CountDevice(CancellationToken.None);
            if (!await _meter.Flush(true)) _logger.LogWarning("The last data use of the proxy could not be saved completely");
        }

        public ProxyStatusModel GetStatus()
        {
            lock (_sync)
            {
                return new ProxyStatusModel
                {
                    State = _state,
                    Code = _code,
                    Message = _message,
                    ActiveConnections = _connections.Count,
                    StartedAt = _startedAt,
                    BytesSent = _meter.TotalSent,
                    BytesReceived = _meter.TotalReceived
                };
            }
        }

        internal FunctionReturnResult GetReadiness()
        {
            lock (_sync) return new FunctionReturnResult { Success = _state == ProxyStateEnum.Running, Code = _code, Message = _message };
        }

        internal void StopByPlan(FunctionReturnResult refusal)
        {
            lock (_sync) _wasRefused = true;
            SetState(ProxyStateEnum.StoppedByPlan, refusal);
        }

        private async Task AcceptConnections()
        {
            while (!_stop.IsCancellationRequested)
            {
                Socket socket;
                try
                {
                    socket = await _listener!.AcceptAsync(_stop.Token);
                }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (SocketException ex)
                {
                    if (_stop.IsCancellationRequested) return;
                    _logger.LogWarning(ex, "The proxy could not accept a connection");
                    await Task.Delay(100);
                    continue;
                }

                lock (_sync)
                {
                    if (_stop.IsCancellationRequested || _connections.Count >= _config.MaxConnections)
                    {
                        socket.Dispose();
                        continue;
                    }

                    var session = _session.Token;
                    Task task = Task.Run(() => Serve(socket, session));
                    _connections.Add(task);
                    _ = task.ContinueWith(t => { lock (_sync) _connections.Remove(t); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
            }
        }

        private async Task Serve(Socket socket, CancellationToken session)
        {
            try
            {
                if (!IsClientAllowed(socket))
                {
                    socket.Dispose();
                    return;
                }
                socket.NoDelay = true;

                var idle = _timings.Idle ?? TimeSpan.FromSeconds(_config.IdleTimeoutSeconds);
                var handler = new ProxyConnectionHandler(this, socket, _config, _login, _dataPath, _meter, _timings, idle);
                await handler.Run(session);
            }
            catch (Exception ex)
            {
                socket.Dispose();
                _logger.LogError(ex, "Unexpected error in a proxy connection");
            }
        }

        private bool IsClientAllowed(Socket socket)
        {
            if (socket.RemoteEndPoint is not IPEndPoint remote || socket.LocalEndPoint is not IPEndPoint local) return false;

            var client = ProxyAddress.Normalize(remote.Address);
            if (_allowedClients.Count > 0 && !_allowedClients.Any(n => n.Contains(client))) return false;
            return IPAddress.IsLoopback(ProxyAddress.Normalize(local.Address)) || !_isModemAddress(local.Address);
        }

        private async Task Monitor()
        {
            try
            {
                while (true)
                {
                    await Task.Delay(_timings.Monitor, _stop.Token);
                    try
                    {
                        bool isStopped;
                        lock (_sync) isStopped = _state == ProxyStateEnum.StoppedByPlan;
                        await CountDevice(_stop.Token);
                        await _meter.Flush(isStopped);
                        await UpdateState();
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogError(ex, "Error while checking the proxy");
                    }
                }
            }
            catch (OperationCanceledException) { /* Ignore */ }
        }

        private async Task CountDevice(CancellationToken cancellationToken)
        {
            var counters = await _dataPath.ReadCounters(cancellationToken);
            if (counters != null && _countersAtStart != null) _meter.CountDevice(counters.Sent - _countersAtStart.Sent, counters.Received - _countersAtStart.Received);
        }

        private async Task UpdateState()
        {
            bool isRunning;
            bool wasRefused;
            lock (_sync) (isRunning, wasRefused) = (_state == ProxyStateEnum.Running, _wasRefused);
            if (!isRunning)
            {
                var plan = await _meter.Check();
                if (plan.Success && wasRefused) plan = await _meter.Prepare();
                if (!plan.Success)
                {
                    StopByPlan(plan);
                    await _dataPath.Stop();
                    return;
                }
                _dataPath.Start(_config.NameServer);
            }

            FunctionReturnResult available;
            try
            {
                available = await _dataPath.CheckAvailable(_stop.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Could not check the modem's data connection");
                available = new FunctionReturnResult { Code = ProxyCodes.NoConnection, Message = "The modem's data connection could not be checked" };
            }
            if (!available.Success)
            {
                SetState(ProxyCodes.IsUnavailable(available.Code) ? ProxyStateEnum.Unavailable : ProxyStateEnum.WaitingForData, available);
                return;
            }

            if (isRunning) return;
            lock (_sync)
            {
                _wasRefused = false;
                (_state, _code, _message) = (ProxyStateEnum.Running, null, null);
            }
        }

        private void SetState(ProxyStateEnum state, FunctionReturnResult reason)
        {
            CancellationTokenSource? closed = null;
            lock (_sync)
            {
                bool isChanged = _state != state;
                (_state, _code, _message) = (state, reason.Code, reason.Message);
                if (!isChanged) return;

                _logger.LogInformation("The proxy on port {Port} is now {State}: {Code}", _config.Port, state, reason.Code);
                if (!_stop.IsCancellationRequested)
                {
                    closed = _session;
                    _session = new CancellationTokenSource();
                }
            }
            closed?.Cancel();
        }
    }
}
