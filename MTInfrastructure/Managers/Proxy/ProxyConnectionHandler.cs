using MTCore.Entities.Helpers;
using MTCore.Entities.Proxy;
using MTCore.Interfaces.Proxy;
using MTInfrastructure.Managers.Proxy.DataPath;
using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MTInfrastructure.Managers.Proxy
{
    internal class ProxyConnectionHandler
    {
        private const int RelayBufferSize = 64 * 1024;
        private const int LookupLease = 4 * 1024;
        private const int MaxAddresses = 4;
        private const int MaxDrainBytes = 256 * 1024;

        private readonly ProxyServer _server;
        private readonly ProxyConfigData _config;
        private readonly ProxyLogin _login;
        private readonly IModemDataPath _dataPath;
        private readonly ProxyDataMeter _meter;
        private readonly ProxyTimings _timings;
        private readonly TimeSpan _idleTimeout;
        private readonly ProxyBufferedConnection _client;

        public ProxyConnectionHandler(ProxyServer server, Socket socket, ProxyConfigData config, ProxyLogin login, IModemDataPath dataPath, ProxyDataMeter meter, ProxyTimings timings, TimeSpan idleTimeout)
        {
            _server = server;
            _client = new ProxyBufferedConnection(socket);
            _config = config;
            _login = login;
            _dataPath = dataPath;
            _meter = meter;
            _timings = timings;
            _idleTimeout = idleTimeout;
        }

        public async Task Run(CancellationToken session)
        {
            try
            {
                using var handshake = CancellationTokenSource.CreateLinkedTokenSource(session);
                handshake.CancelAfter(_timings.Handshake);

                byte first = await _client.PeekByte(handshake.Token);
                bool isSocks = first == 5;
                if (isSocks ? _config.Type == ProxyTypeEnum.Http : _config.Type == ProxyTypeEnum.Socks5 || !char.IsAsciiLetterUpper((char)first))
                {
                    _client.Dispose();
                    return;
                }

                if (isSocks) await ServeSocks(handshake, session);
                else await ServeHttp(handshake, session);
            }
            catch (Exception ex) when (IsConnectionEnd(ex))
            {
                _client.Abort();
            }
            catch
            {
                _client.Abort();
                throw;
            }
        }

        private async Task ServeHttp(CancellationTokenSource handshake, CancellationToken session)
        {
            HttpProxyRequest request;
            try
            {
                byte[]? head;
                while ((head = _client.TryTakeHead()) == null)
                {
                    if (await _client.Fill(handshake.Token) == 0)
                    {
                        _client.Dispose();
                        return;
                    }
                }
                request = HttpProxyMessage.ParseRequest(head);
            }
            catch (ProxyProtocolException ex)
            {
                await SendHttpError(HttpStatusCode.BadRequest, "Bad Request", "PROXY_BAD_REQUEST", ex.Message, session);
                return;
            }

            if (_login.IsRequired)
            {
                var login = HttpProxyMessage.GetLogin(request);
                if (login == null || !await _login.Verify(login.Value.Username, login.Value.Password, session))
                {
                    await SendHttpError(HttpStatusCode.ProxyAuthenticationRequired, "Proxy Authentication Required", "PROXY_LOGIN_REQUIRED", "The proxy needs a valid username and password", session);
                    return;
                }
            }

            var opened = await Connect(request.Host, request.Port, session);
            if (!opened.Success)
            {
                var (status, reason) = opened.Code switch
                {
                    ProxyCodes.AddressRefused => (HttpStatusCode.Forbidden, "Forbidden"),
                    ProxyCodes.Timeout => (HttpStatusCode.GatewayTimeout, "Gateway Timeout"),
                    ProxyCodes.ConnectionRefused or ProxyCodes.HostUnreachable or ProxyCodes.NetworkUnreachable or ProxyCodes.ConnectionFailed
                        or ProxyCodes.NameNotFound or ProxyCodes.NameLookupFailed => (HttpStatusCode.BadGateway, "Bad Gateway"),
                    _ => (HttpStatusCode.ServiceUnavailable, "Service Unavailable")
                };
                await SendHttpError(status, reason, opened.Code!, opened.Message!, session);
                return;
            }

            var server = new ProxyBufferedConnection(opened.Data!);
            if (request.IsConnect)
            {
                await Relay(server, session, async idle => await _client.Write("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray(), idle.Token), null);
                return;
            }
            await Relay(server, session, idle => SendToServer(server, HttpProxyMessage.CreateRequestHead(request), idle), request);
        }

        private async Task ServeSocks(CancellationTokenSource handshake, CancellationToken session)
        {
            byte[] greeting = await _client.ReadExact(2, handshake.Token);
            byte[] methods = await _client.ReadExact(greeting[1], handshake.Token);
            byte method = _login.IsRequired ? (byte)2 : (byte)0;
            if (!methods.Contains(method))
            {
                await SendAndClose(new byte[] { 5, 0xFF }, session);
                return;
            }
            await _client.Write(new byte[] { 5, method }, handshake.Token);

            if (_login.IsRequired)
            {
                byte[] start = await _client.ReadExact(2, handshake.Token);
                string username = Encoding.UTF8.GetString(await _client.ReadExact(start[1], handshake.Token));
                byte[] length = await _client.ReadExact(1, handshake.Token);
                string password = Encoding.UTF8.GetString(await _client.ReadExact(length[0], handshake.Token));
                if (start[0] != 1 || !await _login.Verify(username, password, session))
                {
                    await SendAndClose(new byte[] { 1, 1 }, session);
                    return;
                }
                await _client.Write(new byte[] { 1, 0 }, handshake.Token);
            }

            byte[] request = await _client.ReadExact(4, handshake.Token);
            string host;
            switch (request[3])
            {
                case 1:
                    host = new IPAddress(await _client.ReadExact(4, handshake.Token)).ToString();
                    break;
                case 3:
                    byte[] nameLength = await _client.ReadExact(1, handshake.Token);
                    host = Encoding.Latin1.GetString(await _client.ReadExact(nameLength[0], handshake.Token));
                    break;
                case 4:
                    host = new IPAddress(await _client.ReadExact(16, handshake.Token)).ToString();
                    break;
                default:
                    await SendSocksReply(8, session);
                    return;
            }
            byte[] portBytes = await _client.ReadExact(2, handshake.Token);
            int port = (portBytes[0] << 8) | portBytes[1];

            if (request[0] != 5 || request[1] != 1)
            {
                await SendSocksReply(request[0] == 5 ? (byte)7 : (byte)1, session);
                return;
            }

            var opened = await Connect(host, port, session);
            if (!opened.Success)
            {
                await SendSocksReply(opened.Code switch
                {
                    ProxyCodes.ConnectionRefused => 5,
                    ProxyCodes.HostUnreachable or ProxyCodes.NameNotFound or ProxyCodes.NameLookupFailed => 4,
                    ProxyCodes.Timeout => 6,
                    ProxyCodes.ConnectionFailed => 1,
                    ProxyCodes.NetworkUnreachable or ProxyCodes.NoConnection or ProxyCodes.LinkLost or ProxyCodes.AdapterMissing or ProxyCodes.AdapterDisabled or ProxyCodes.ModemDisconnected => 3,
                    _ => 2
                }, session);
                return;
            }

            await Relay(new ProxyBufferedConnection(opened.Data!), session, async idle => await _client.Write(CreateSocksReply(0), idle.Token), null);
        }

        private async Task<FunctionReturnResult<IModemDataConnection>> Connect(string host, int port, CancellationToken session)
        {
            var result = new FunctionReturnResult<IModemDataConnection>();

            var ready = _server.GetReadiness();
            if (!ready.Success)
            {
                (result.Code, result.Message) = (ready.Code, ready.Message);
                return result;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session);
            timeout.CancelAfter(_timings.Connect);
            try
            {
                List<IPAddress> addresses;
                if (IPAddress.TryParse(host, out var literal))
                {
                    addresses = new List<IPAddress> { literal };
                }
                else
                {
                    if (ProxyAddress.IsLocalName(host)) return Refused(result);
                    if (!ProxyAddress.IsValidName(host))
                    {
                        (result.Code, result.Message) = (ProxyCodes.NameNotFound, "The server name is not valid");
                        return result;
                    }

                    var lookup = await LookupName(host, timeout.Token);
                    if (!lookup.Success)
                    {
                        (result.Code, result.Message) = (lookup.Code, lookup.Message);
                        return result;
                    }
                    addresses = lookup.Data!.Addresses;
                }

                var own = NetworkSnapshot.Get().Addresses;
                addresses = addresses.Select(ProxyAddress.Normalize).Distinct()
                    .Where(a => !own.Contains(a) && !IsAlwaysRefused(a) && (_config.AllowPrivateAddresses || ProxyAddress.IsPublic(a)))
                    .Take(MaxAddresses).ToList();
                if (addresses.Count == 0 || port == 0) return Refused(result);

                foreach (var address in addresses)
                {
                    using var attempt = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                    attempt.CancelAfter(_timings.ConnectAttempt);
                    try
                    {
                        result = await _dataPath.OpenConnection(address, port, attempt.Token);
                    }
                    catch (OperationCanceledException) when (!timeout.IsCancellationRequested)
                    {
                        result = new FunctionReturnResult<IModemDataConnection> { Code = ProxyCodes.Timeout, Message = "The server did not answer in time" };
                    }
                    if (result.Success) return result;
                }
                return result;
            }
            catch (OperationCanceledException) when (!session.IsCancellationRequested)
            {
                return new FunctionReturnResult<IModemDataConnection> { Code = ProxyCodes.Timeout, Message = "The server did not answer in time" };
            }
        }

        private async Task<FunctionReturnResult<ModemNameLookup>> LookupName(string host, CancellationToken cancellationToken)
        {
            var lease = await _meter.Take(LookupLease, cancellationToken);
            if (!lease.Success)
            {
                _server.StopByPlan(new FunctionReturnResult { Code = lease.Code, Message = lease.Message });
                return new FunctionReturnResult<ModemNameLookup> { Code = lease.Code, Message = lease.Message };
            }

            long sent = 0;
            long received = 0;
            try
            {
                var lookup = await _dataPath.LookupName(host, cancellationToken);
                if (lookup.Data != null) (sent, received) = (lookup.Data.BytesSent, lookup.Data.BytesReceived);
                return lookup;
            }
            finally
            {
                _meter.Settle(lease.Data!, sent, received);
            }
        }

        private async Task Relay(ProxyBufferedConnection server, CancellationToken session, Func<IdleTimer, Task> begin, HttpProxyRequest? request)
        {
            using var idle = new IdleTimer(_idleTimeout, session);
            try
            {
                await begin(idle);
                if (request == null)
                {
                    Task upload = StopOthersOnError(CopyToServer(server, null, idle), idle);
                    Task download = StopOthersOnError(CopyToClient(server, idle), idle);
                    await Task.WhenAll(upload, download);
                }
                else
                {
                    using var body = CancellationTokenSource.CreateLinkedTokenSource(idle.Token);
                    Task upload = StopOthersOnError(CopyToServer(server, request.Body, idle, body.Token), idle);
                    try
                    {
                        await CopyResponse(server, request.Method, idle);
                    }
                    finally
                    {
                        body.Cancel();
                        await upload.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    }
                    await CloseClient(session);
                }
                _client.Dispose();
                server.Dispose();
            }
            catch
            {
                _client.Abort();
                server.Abort();
                throw;
            }
        }

        private async Task CopyToServer(ProxyBufferedConnection server, HttpBody? body, IdleTimer idle, CancellationToken cancellationToken = default)
        {
            var token = cancellationToken.CanBeCanceled ? cancellationToken : idle.Token;
            while (body == null || !body.IsComplete)
            {
                await _client.WaitForData(token);
                byte[] buffer = ArrayPool<byte>.Shared.Rent(RelayBufferSize);
                try
                {
                    int count = await _client.Read(buffer.AsMemory(0, RelayBufferSize), token);
                    if (count == 0)
                    {
                        if (body != null) throw new ProxyProtocolException("The request body is not complete");
                        server.CompleteSending();
                        return;
                    }
                    idle.Reset();

                    if (body != null) count = body.Accept(buffer.AsSpan(0, count));
                    try
                    {
                        await SendToServer(server, buffer.AsMemory(0, count), idle, token);
                    }
                    catch (SocketException) when (body != null)
                    {
                        return;
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
        }

        private Task SendToServer(ProxyBufferedConnection server, ReadOnlyMemory<byte> data, IdleTimer idle)
        {
            return SendToServer(server, data, idle, idle.Token);
        }

        private async Task SendToServer(ProxyBufferedConnection server, ReadOnlyMemory<byte> data, IdleTimer idle, CancellationToken cancellationToken)
        {
            while (data.Length > 0)
            {
                var lease = await TakeData(data.Length, cancellationToken);
                _meter.Settle(lease, lease.Bytes, 0);
                await server.Write(data[..lease.Bytes], cancellationToken);
                idle.Reset();
                data = data[lease.Bytes..];
            }
        }

        private async Task CopyToClient(ProxyBufferedConnection server, IdleTimer idle)
        {
            while (true)
            {
                await server.WaitForData(idle.Token);
                byte[] buffer = ArrayPool<byte>.Shared.Rent(RelayBufferSize);
                try
                {
                    int count = await ReadFromServer(server, buffer.AsMemory(0, RelayBufferSize), idle);
                    if (count == 0)
                    {
                        _client.CompleteSending();
                        return;
                    }
                    await _client.Write(buffer.AsMemory(0, count), idle.Token);
                    idle.Reset();
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
        }

        private async Task CopyResponse(ProxyBufferedConnection server, string method, IdleTimer idle)
        {
            HttpProxyResponse response;
            do
            {
                byte[]? head;
                while ((head = server.TryTakeHead()) == null)
                {
                    await server.WaitForData(idle.Token);
                    if (await FillFromServer(server, idle) == 0) throw new ProxyProtocolException("The server closed the connection without an answer");
                }
                response = HttpProxyMessage.ParseResponse(head, method);
                await _client.Write(response.Head, idle.Token);
                idle.Reset();
            }
            while (response.Status < 200);

            while (!response.Body.IsComplete)
            {
                await server.WaitForData(idle.Token);
                byte[] buffer = ArrayPool<byte>.Shared.Rent(RelayBufferSize);
                try
                {
                    int count = server.Buffered > 0
                        ? server.TakeBuffered(buffer.AsSpan(0, RelayBufferSize))
                        : await ReadFromServer(server, buffer.AsMemory(0, RelayBufferSize), idle);
                    if (count == 0)
                    {
                        if (response.Body.CanEndNow) return;
                        throw new ProxyProtocolException("The server closed the connection too early");
                    }

                    await _client.Write(buffer.AsMemory(0, response.Body.Accept(buffer.AsSpan(0, count))), idle.Token);
                    idle.Reset();
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
        }

        private Task<int> ReadFromServer(ProxyBufferedConnection server, Memory<byte> buffer, IdleTimer idle)
        {
            return ReadMetered(buffer.Length, idle, maximum => server.Read(buffer[..maximum], idle.Token));
        }

        private Task<int> FillFromServer(ProxyBufferedConnection server, IdleTimer idle)
        {
            return ReadMetered(RelayBufferSize, idle, maximum => server.Fill(idle.Token, maximum));
        }

        private async Task<int> ReadMetered(int maximum, IdleTimer idle, Func<int, ValueTask<int>> read)
        {
            var lease = await TakeData(maximum, idle.Token);
            int count = 0;
            try
            {
                count = await read(lease.Bytes);
                idle.Reset();
                return count;
            }
            finally
            {
                _meter.Settle(lease, 0, count);
            }
        }

        private async Task<ProxyDataLease> TakeData(int bytes, CancellationToken cancellationToken)
        {
            var lease = await _meter.Take(bytes, cancellationToken);
            if (lease.Success) return lease.Data!;

            _server.StopByPlan(new FunctionReturnResult { Code = lease.Code, Message = lease.Message });
            throw new OperationCanceledException();
        }

        private static async Task StopOthersOnError(Task task, IdleTimer idle)
        {
            try
            {
                await task;
            }
            catch
            {
                idle.Cancel();
                throw;
            }
        }

        private Task SendSocksReply(byte code, CancellationToken session)
        {
            return SendAndClose(CreateSocksReply(code), session);
        }

        private static byte[] CreateSocksReply(byte code)
        {
            return new byte[] { 5, code, 0, 1, 0, 0, 0, 0, 0, 0 };
        }

        private Task SendHttpError(HttpStatusCode status, string reason, string code, string message, CancellationToken session)
        {
            return SendAndClose(HttpProxyMessage.CreateErrorResponse(status, reason, code, message, status == HttpStatusCode.ProxyAuthenticationRequired), session);
        }

        private async Task SendAndClose(byte[] data, CancellationToken session)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session);
            timeout.CancelAfter(_timings.Handshake);
            await _client.Write(data, timeout.Token);
            await CloseClient(session);
            _client.Dispose();
        }

        private async Task CloseClient(CancellationToken session)
        {
            _client.CompleteSending();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session);
            timeout.CancelAfter(_timings.Drain);
            var buffer = new byte[4096];
            int drained = 0;
            try
            {
                while (drained < MaxDrainBytes)
                {
                    int count = await _client.Read(buffer, timeout.Token);
                    if (count == 0) return;
                    drained += count;
                }
            }
            catch (OperationCanceledException) { /* Ignore */ }
            catch (SocketException) { /* Ignore */ }
        }

        private static FunctionReturnResult<IModemDataConnection> Refused(FunctionReturnResult<IModemDataConnection> result)
        {
            result.Code = ProxyCodes.AddressRefused;
            result.Message = "The proxy does not connect to local or private addresses";
            return result;
        }

        private static bool IsAlwaysRefused(IPAddress address)
        {
            return IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.Broadcast)
                || address.IsIPv6Multicast || (address.AddressFamily == AddressFamily.InterNetwork && address.GetAddressBytes()[0] is 0 or 127 or (>= 224 and <= 239));
        }

        private static bool IsConnectionEnd(Exception ex)
        {
            return ex is OperationCanceledException or SocketException or ObjectDisposedException or ProxyProtocolException;
        }

        private class IdleTimer : IDisposable
        {
            private readonly CancellationTokenSource _source;
            private readonly TimeSpan _timeout;

            public IdleTimer(TimeSpan timeout, CancellationToken session)
            {
                _timeout = timeout;
                _source = CancellationTokenSource.CreateLinkedTokenSource(session);
                _source.CancelAfter(timeout);
            }

            public CancellationToken Token => _source.Token;

            public void Reset()
            {
                _source.CancelAfter(_timeout);
            }

            public void Cancel()
            {
                _source.Cancel();
            }

            public void Dispose()
            {
                _source.Dispose();
            }
        }
    }
}
