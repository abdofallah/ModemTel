using Microsoft.Extensions.Logging;
using MTCore.Entities.Helpers;
using MTCore.Entities.Proxy;
using MTCore.Interfaces.Proxy;
using MTInfrastructure.Managers.Modem.Quectel;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Managers.Proxy.DataPath
{
    public class ModemHelperTimings
    {
        public TimeSpan Watch { get; set; } = TimeSpan.FromSeconds(5);
        public TimeSpan FirstRetry { get; set; } = TimeSpan.FromSeconds(5);
        public TimeSpan LastRetry { get; set; } = TimeSpan.FromMinutes(5);
        public TimeSpan DeviceCache { get; set; } = TimeSpan.FromSeconds(15);
    }

    public class ModemHelperDataPath : IModemDataPath
    {
        public const string ResourceName = "modemtel-data-helper";

        private const string LinkLostMessage = "The USB connection to the modem's data helper was lost. ModemTel is trying to reconnect. No other internet connection is used";
        private const string RemoteFolder = "/run/modemtel-data";
        private const string RemoteProgram = RemoteFolder + "/modemtel-data";
        private const int AllowedMisses = 2;
        private static readonly TimeSpan ShortCommand = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan PushCommand = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan StopCommand = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan StartCommand = TimeSpan.FromSeconds(100);

        private static readonly Regex Ready = new Regex(@"^ready port=(\d+) token=([0-9a-f]{64})\s*$", RegexOptions.Multiline);
        private static readonly Regex Totals = new Regex(@"^rmnet0: .*?(\d+) bytes sent, (\d+) received", RegexOptions.Multiline);
        private static readonly Regex BootId = new Regex(@"^[0-9a-f]{8}-[0-9a-f-]{27}", RegexOptions.Multiline);

        private readonly Func<FunctionReturnResult> _checkModem;
        private readonly Func<Task<FunctionReturnResult>> _canStart;
        private readonly IAdbClient _adb;
        private readonly AdbLink _adbLink;
        private readonly byte[]? _program;
        private readonly ModemHelperTimings _timings;
        private readonly ILogger _logger;
        private readonly ModemRelayDataPath _relayPath;

        private readonly object _sync = new object();
        private readonly SemaphoreSlim _linkLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _countLock = new SemaphoreSlim(1, 1);
        private CancellationTokenSource? _stop = null;
        private Task _loop = Task.CompletedTask;
        private RunningHelper? _running = null;
        private FunctionReturnResult _failure = Failed("The modem's data connection is not started");
        private AdbLinkResult? _link = null;
        private long _linkCheckedAt = 0;
        private volatile bool _hasSeenDevice = false;
        private long _sent = 0;
        private long _received = 0;

        public ModemHelperDataPath(Func<FunctionReturnResult> checkModem, Func<Task<FunctionReturnResult>> canStart, IAdbClient adb, AdbLink adbLink, byte[]? program, ILogger logger, ModemHelperTimings? timings = null)
        {
            _checkModem = checkModem;
            _canStart = canStart;
            _adb = adb;
            _adbLink = adbLink;
            _program = program;
            _logger = logger;
            _timings = timings ?? new ModemHelperTimings();
            _relayPath = new ModemRelayDataPath(() => Volatile.Read(ref _running)?.Endpoint);
        }

        public static byte[]? ReadProgram()
        {
            using var resource = typeof(ModemHelperDataPath).Assembly.GetManifestResourceStream(ResourceName);
            if (resource == null) return null;
            using var memory = new MemoryStream();
            resource.CopyTo(memory);
            return memory.ToArray();
        }

        public void Start(string? nameServer)
        {
            lock (_sync)
            {
                if (_stop != null) return;
                _stop = new CancellationTokenSource();
                _failure = Failed("The modem's data connection is being started");
                var token = _stop.Token;
                _loop = Task.Run(() => Run(nameServer, token));
            }
        }

        public async Task Stop()
        {
            Task loop;
            lock (_sync)
            {
                _stop?.Cancel();
                loop = _loop;
            }
            await loop;
            lock (_sync)
            {
                if (_loop != loop) return;
                _stop = null;
                _failure = Failed("The modem's data connection is not started");
            }
        }

        public async Task<FunctionReturnResult> CheckAvailable(CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _running) != null)
            {
                var modem = _checkModem();
                return modem.Success ? Explain(await _relayPath.CheckAvailable(cancellationToken)) : modem;
            }

            var device = await FindDevice(false, cancellationToken);
            if (!device.Success) return new FunctionReturnResult { Code = device.Code, Message = device.Message };
            lock (_sync) return _failure;
        }

        public async Task<ProxyDataAmount?> ReadCounters(CancellationToken cancellationToken)
        {
            await ReadStatus(cancellationToken);
            return new ProxyDataAmount { Sent = Interlocked.Read(ref _sent), Received = Interlocked.Read(ref _received) };
        }

        public async Task<FunctionReturnResult<ModemNameLookup>> LookupName(string host, CancellationToken cancellationToken)
        {
            return Explain(await _relayPath.LookupName(host, cancellationToken));
        }

        public async Task<FunctionReturnResult<IModemDataConnection>> OpenConnection(IPAddress address, int port, CancellationToken cancellationToken)
        {
            return Explain(await _relayPath.OpenConnection(address, port, cancellationToken));
        }

        public bool OwnsAddress(IPAddress address)
        {
            return false;
        }

        private async Task Run(string? nameServer, CancellationToken cancellationToken)
        {
            var retry = _timings.FirstRetry;
            int misses = 0;
            try
            {
                while (true)
                {
                    TimeSpan wait = _timings.Watch;
                    try
                    {
                        var running = _running;
                        if (running != null)
                        {
                            if (await ReadStatus(cancellationToken))
                            {
                                misses = 0;
                            }
                            else
                            {
                                var device = await FindUsableDevice(cancellationToken);
                                if (device.Success)
                                {
                                    if (await TakeOver(running, device.Data!, cancellationToken)) misses = 0;
                                    else if (!await IsLinkLost(cancellationToken)) misses++;

                                    if (misses >= AllowedMisses)
                                    {
                                        _logger.LogWarning("The proxy lost the modem's data connection and starts it again");
                                        if (await EndHelper(running, device.Data!, "The modem's data connection was lost and is being started again", true))
                                        {
                                            misses = 0;
                                            continue;
                                        }
                                    }
                                }
                            }
                        }
                        else
                        {
                            var device = await FindUsableDevice(cancellationToken);
                            if (device.Success)
                            {
                                var started = await _canStart();
                                bool isAllowed = started.Success;
                                if (isAllowed) started = await StartHelper(device.Data!, nameServer, cancellationToken);
                                if (started.Success)
                                {
                                    retry = _timings.FirstRetry;
                                    continue;
                                }

                                if (isAllowed && await IsLinkLost(cancellationToken))
                                {
                                    isAllowed = false;
                                    started = new FunctionReturnResult { Code = ProxyCodes.LinkLost, Message = LinkLostMessage };
                                }

                                SetFailure(started);
                                if (isAllowed)
                                {
                                    _logger.LogWarning("The modem's data connection could not be started: {Reason}", started.Message);
                                    wait = retry;
                                    retry = TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, _timings.LastRetry.Ticks));
                                }
                            }
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogError(ex, "Error while watching the modem's data connection");
                    }
                    await Task.Delay(wait, cancellationToken);
                }
            }
            catch (OperationCanceledException) { /* Ignore */ }

            await StopHelper();
        }

        private async Task StopHelper()
        {
            try
            {
                var running = _running;
                if (running != null) await ReadStatus(CancellationToken.None);

                using var limit = new CancellationTokenSource(ShortCommand);
                var device = await FindUsableDevice(limit.Token);
                if (device.Success)
                {
                    if (running != null) await EndHelper(running, device.Data!, "The proxy is stopping", false);
                    else await Shell(device.Data!, StopCommand, CancellationToken.None, $"[ -x {RemoteProgram} ] && {RemoteProgram} stop");
                    return;
                }

                Volatile.Write(ref _running, null);
                if (running != null) _logger.LogWarning("The modem cannot be reached to stop its data connection. It ends by itself after 2 minutes");
            }
            catch (OperationCanceledException)
            {
                Volatile.Write(ref _running, null);
                _logger.LogWarning("The modem did not come back in time to stop its data connection. It ends by itself after 2 minutes");
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _running, null);
                _logger.LogError(ex, "The modem's data connection could not be stopped. It ends by itself after 2 minutes");
            }
        }

        private async Task<FunctionReturnResult> StartHelper(string device, string? nameServer, CancellationToken cancellationToken)
        {
            if (!await Install(device, cancellationToken)) return Failed("The data helper could not be copied to the modem");

            var (_, status) = await Shell(device, ShortCommand, cancellationToken, RemoteProgram + " status");
            if (!status.Contains("clean: yes")) await Shell(device, StopCommand, cancellationToken, RemoteProgram + " stop");

            var totals = await ReadTotals(device, cancellationToken);
            string options = " relay seconds=0" + (nameServer == null ? string.Empty : " dns=" + nameServer);
            var (_, output) = await Shell(device, StartCommand, cancellationToken, RemoteProgram + options);
            var ready = Ready.Match(output.Replace("\r", string.Empty));
            if (!ready.Success) return Failed(GetReason(output));

            string remotePort = ready.Groups[1].Value;
            int? port = await CreateForward(device, remotePort, cancellationToken);
            if (port == null) return Failed("The connection to the modem's data helper could not be made");

            Volatile.Write(ref _running, new RunningHelper
            {
                Device = device,
                RemotePort = remotePort,
                Endpoint = CreateEndpoint(port.Value, Convert.FromHexString(ready.Groups[2].Value)),
                TotalsAtStart = totals
            });
            _logger.LogInformation("The modem's data connection for the proxy is ready");
            return new FunctionReturnResult { Success = true };
        }

        private async Task<bool> TakeOver(RunningHelper running, string device, CancellationToken cancellationToken)
        {
            await RemoveForward(device, running);
            int? port = await CreateForward(device, running.RemotePort, cancellationToken);
            if (port == null) return false;

            running.Device = device;
            running.Endpoint = CreateEndpoint(port.Value, running.Endpoint.Token);
            if (!await ReadStatus(cancellationToken)) return false;

            _logger.LogInformation("The connection to the modem's data helper was lost and is back");
            return true;
        }

        private async Task<bool> EndHelper(RunningHelper running, string device, string reason, bool canTryAgain)
        {
            await Shell(device, StopCommand, CancellationToken.None, $"[ -x {RemoteProgram} ] && {RemoteProgram} stop");
            var totals = await ReadTotals(device, CancellationToken.None);
            if (totals == null && canTryAgain && await IsLinkLost(CancellationToken.None)) return false;

            SetFailure(Failed(reason));
            Volatile.Write(ref _running, null);
            await RemoveForward(device, running);
            await CountRest(running, totals);
            return true;
        }

        private async Task CountRest(RunningHelper running, ModemTotals? totals)
        {
            var start = running.TotalsAtStart;
            if (start == null || totals == null || start.BootId != totals.BootId) return;

            await _countLock.WaitAsync();
            try
            {
                uint sent = (uint)(totals.Sent - (start.Sent + running.Sent));
                uint received = (uint)(totals.Received - (start.Received + running.Received));
                if (sent > int.MaxValue || received > int.MaxValue) return;

                Interlocked.Add(ref _sent, sent);
                Interlocked.Add(ref _received, received);
            }
            finally
            {
                _countLock.Release();
            }
        }

        private async Task<bool> ReadStatus(CancellationToken cancellationToken)
        {
            await _countLock.WaitAsync(cancellationToken);
            try
            {
                var running = Volatile.Read(ref _running);
                if (running == null) return false;

                var status = await _relayPath.ReadStatus(cancellationToken);
                if (!status.Success) return false;

                Interlocked.Add(ref _sent, Math.Max(0, status.Data!.BytesSent - running.Sent));
                Interlocked.Add(ref _received, Math.Max(0, status.Data.BytesReceived - running.Received));
                running.Sent = status.Data.BytesSent;
                running.Received = status.Data.BytesReceived;
                return true;
            }
            finally
            {
                _countLock.Release();
            }
        }

        private async Task<ModemTotals?> ReadTotals(string device, CancellationToken cancellationToken)
        {
            var (_, output) = await Shell(device, ShortCommand, cancellationToken, $"cat /proc/sys/kernel/random/boot_id; {RemoteProgram} status");
            var boot = BootId.Match(output);
            var totals = Totals.Match(output);
            if (!boot.Success || !totals.Success || !long.TryParse(totals.Groups[1].Value, out long sent) || !long.TryParse(totals.Groups[2].Value, out long received)) return null;
            return new ModemTotals { BootId = boot.Value, Sent = sent, Received = received };
        }

        private async Task<bool> Install(string device, CancellationToken cancellationToken)
        {
            string hash = Convert.ToHexString(SHA256.HashData(_program!)).ToLowerInvariant();
            if (await HasProgram(device, hash, cancellationToken)) return true;

            await Shell(device, StopCommand, cancellationToken, $"[ -x {RemoteProgram} ] && {RemoteProgram} stop");
            await Shell(device, ShortCommand, cancellationToken, $"mkdir -p {RemoteFolder} && chmod 700 {RemoteFolder} && rm -f {RemoteProgram}");

            string localPath = Path.Combine(Path.GetTempPath(), $"{ResourceName}-{Guid.NewGuid():N}");
            try
            {
                await File.WriteAllBytesAsync(localPath, _program!, cancellationToken);
                await _adb.Run(PushCommand, cancellationToken, "-t", device, "push", localPath, RemoteProgram);
            }
            finally
            {
                File.Delete(localPath);
            }
            await Shell(device, ShortCommand, cancellationToken, "chmod 700 " + RemoteProgram);
            return await HasProgram(device, hash, cancellationToken);
        }

        private async Task<bool> HasProgram(string device, string hash, CancellationToken cancellationToken)
        {
            var (_, output) = await Shell(device, ShortCommand, cancellationToken, "sha256sum " + RemoteProgram);
            return output.Contains(hash, StringComparison.OrdinalIgnoreCase);
        }

        private async Task<int?> CreateForward(string device, string remotePort, CancellationToken cancellationToken)
        {
            var (isForwarded, output) = await _adb.Run(ShortCommand, cancellationToken, "-t", device, "forward", "tcp:0", "tcp:" + remotePort);
            string? last = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            return isForwarded && int.TryParse(last, out int port) && port is > 0 and <= 65535 ? port : null;
        }

        private Task RemoveForward(string device, RunningHelper running)
        {
            return _adb.Run(ShortCommand, CancellationToken.None, "-t", device, "forward", "--remove", "tcp:" + running.Endpoint.Address.Port);
        }

        private async Task<FunctionReturnResult<string>> FindUsableDevice(CancellationToken cancellationToken)
        {
            var refused = CheckUsable();
            if (refused != null) return refused;

            var link = await ReadLink(true, cancellationToken);
            if (link.State == AdbLinkState.Offline) link = await _adbLink.Recover(cancellationToken);
            return ToDevice(link);
        }

        private async Task<bool> IsLinkLost(CancellationToken cancellationToken)
        {
            return (await FindDevice(true, cancellationToken)).Code == ProxyCodes.LinkLost;
        }

        private async Task<FunctionReturnResult<string>> FindDevice(bool isFresh, CancellationToken cancellationToken)
        {
            return CheckUsable() ?? ToDevice(await ReadLink(isFresh, cancellationToken));
        }

        private FunctionReturnResult<string>? CheckUsable()
        {
            var modem = _checkModem();
            if (!modem.Success) return new FunctionReturnResult<string> { Code = modem.Code, Message = modem.Message };
            return _program == null ? NoDevice(ProxyCodes.NotSupported, "The data helper is missing from this build") : null;
        }

        private async Task<AdbLinkResult> ReadLink(bool isFresh, CancellationToken cancellationToken)
        {
            await _linkLock.WaitAsync(cancellationToken);
            try
            {
                if (!isFresh && _link != null && Environment.TickCount64 - _linkCheckedAt < _timings.DeviceCache.TotalMilliseconds) return _link;

                _link = await _adbLink.Find(cancellationToken);
                _linkCheckedAt = Environment.TickCount64;
                return _link;
            }
            finally
            {
                _linkLock.Release();
            }
        }

        private FunctionReturnResult<string> ToDevice(AdbLinkResult link)
        {
            if (link.State == AdbLinkState.Ready)
            {
                _hasSeenDevice = true;
                return new FunctionReturnResult<string> { Success = true, Data = link.TransportId };
            }
            if (link.State == AdbLinkState.Several) return NoDevice(ProxyCodes.NotSupported, "The proxy works with one EG25 at a time. More than one is connected");
            if (_hasSeenDevice || link.State is AdbLinkState.Offline or AdbLinkState.NotReady) return NoDevice(ProxyCodes.LinkLost, LinkLostMessage);
            if (link.State == AdbLinkState.Absent) return NoDevice(ProxyCodes.NotSupported, "The proxy works only with the community firmware on this modem. It was not found over adb");
            return NoDevice(ProxyCodes.NotSupported, "The proxy needs adb to reach the modem, and adb could not be used. Set QuectelVoiceBridge:AdbPath in appsettings.json");
        }
        private Task<(bool Success, string Output)> Shell(string device, TimeSpan timeout, CancellationToken cancellationToken, string command)
        {
            return _adb.Run(timeout, cancellationToken, "-t", device, "shell", command);
        }

        private void SetFailure(FunctionReturnResult failure)
        {
            lock (_sync) _failure = failure;
        }

        private FunctionReturnResult Explain(FunctionReturnResult result)
        {
            (result.Code, result.Message) = GetReason(result.Code, result.Message);
            return result;
        }

        private FunctionReturnResult<T> Explain<T>(FunctionReturnResult<T> result)
        {
            (result.Code, result.Message) = GetReason(result.Code, result.Message);
            return result;
        }

        private (string? Code, string? Message) GetReason(string? code, string? message)
        {
            if (code != ProxyCodes.NoConnection) return (code, message);
            if (Volatile.Read(ref _running) != null) return (ProxyCodes.LinkLost, LinkLostMessage);
            lock (_sync) return (_failure.Code, _failure.Message);
        }

        private static string GetReason(string output)
        {
            if (output.Contains("ROAMING")) return "The SIM is roaming. The proxy does not use mobile data abroad";
            if (output.Contains("roaming unknown")) return "The modem did not say whether the SIM is roaming, so no mobile data is used";
            if (output.Contains("not registered")) return "The modem is not connected to a mobile network";
            if (output.Contains("start data connection: refused")) return "The mobile network refused the data connection";
            if (output.Contains("is already on")) return "Something else in the modem already uses its data connection";
            return "The modem's data connection could not be started";
        }

        private static ModemRelayEndpoint CreateEndpoint(int port, byte[] token)
        {
            return new ModemRelayEndpoint { Address = new IPEndPoint(IPAddress.Loopback, port), Token = token };
        }

        private static FunctionReturnResult Failed(string message)
        {
            return new FunctionReturnResult { Code = ProxyCodes.NoConnection, Message = message };
        }

        private static FunctionReturnResult<string> NoDevice(string code, string message)
        {
            return new FunctionReturnResult<string> { Code = code, Message = message };
        }

        private class ModemTotals
        {
            public string BootId { get; set; } = string.Empty;
            public long Sent { get; set; } = 0;
            public long Received { get; set; } = 0;
        }

        private class RunningHelper
        {
            public string Device { get; set; } = string.Empty;
            public string RemotePort { get; set; } = string.Empty;
            public ModemRelayEndpoint Endpoint { get; set; } = new ModemRelayEndpoint();
            public ModemTotals? TotalsAtStart { get; set; } = null;
            public long Sent { get; set; } = 0;
            public long Received { get; set; } = 0;
        }
    }
}
