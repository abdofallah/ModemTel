using MTCore.Entities.Helpers;
using MTCore.Entities.Proxy;
using MTCore.Interfaces.Proxy;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MTInfrastructure.Managers.Proxy.DataPath
{
    public class ModemRelayEndpoint
    {
        public IPEndPoint Address { get; set; } = new IPEndPoint(IPAddress.Loopback, 0);
        public byte[] Token { get; set; } = Array.Empty<byte>();
    }

    public class ModemRelayStatus
    {
        public long BytesSent { get; set; } = 0;
        public long BytesReceived { get; set; } = 0;
        public int SecondsLeft { get; set; } = 0;
        public int OpenConnections { get; set; } = 0;
    }

    public class ModemRelayDataPath : IModemDataPath
    {
        private enum Operation : byte { Connect = 1, Lookup = 2, Status = 3 }

        private const int TokenLength = 32;
        private const int StatusLength = 22;
        private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(5);

        private readonly Func<ModemRelayEndpoint?> _getRelay;
        private readonly IAdapterIsolation _isolation;

        public ModemRelayDataPath(Func<ModemRelayEndpoint?> getRelay, IAdapterIsolation isolation)
        {
            _getRelay = getRelay;
            _isolation = isolation;
        }

        public async Task<FunctionReturnResult> CheckAvailable(CancellationToken cancellationToken)
        {
            var status = await ReadStatus(cancellationToken);
            return new FunctionReturnResult { Success = status.Success, Code = status.Code, Message = status.Message };
        }

        public bool OwnsAddress(IPAddress address)
        {
            return false;
        }

        public async Task<FunctionReturnResult<ModemRelayStatus>> ReadStatus(CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(StatusTimeout);
            try
            {
                var opened = await Ask(Operation.Status, Array.Empty<byte>(), timeout.Token);
                if (!opened.Success) return Failed<ModemRelayStatus>(opened);

                using var connection = opened.Data!;
                byte[] reply = await ReadExact(connection, StatusLength, timeout.Token);
                return new FunctionReturnResult<ModemRelayStatus>
                {
                    Success = true,
                    Data = new ModemRelayStatus
                    {
                        BytesSent = BinaryPrimitives.ReadInt64BigEndian(reply),
                        BytesReceived = BinaryPrimitives.ReadInt64BigEndian(reply.AsSpan(8)),
                        SecondsLeft = BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(16)),
                        OpenConnections = BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(20))
                    }
                };
            }
            catch (Exception ex) when (IsRelayGone(ex, cancellationToken))
            {
                return NotRunning<ModemRelayStatus>();
            }
        }

        public async Task<FunctionReturnResult<IModemDataConnection>> OpenConnection(IPAddress address, int port, CancellationToken cancellationToken)
        {
            if (address.AddressFamily != AddressFamily.InterNetwork)
            {
                return new FunctionReturnResult<IModemDataConnection> { Code = ProxyCodes.NetworkUnreachable, Message = "The modem has no connection to this address" };
            }

            var body = new byte[6];
            address.TryWriteBytes(body, out _);
            BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(4), (ushort)port);
            try
            {
                var opened = await Ask(Operation.Connect, body, cancellationToken);
                if (!opened.Success) return Failed<IModemDataConnection>(opened);
                return new FunctionReturnResult<IModemDataConnection> { Success = true, Data = new ModemRelayConnection(opened.Data!) };
            }
            catch (Exception ex) when (IsRelayGone(ex, cancellationToken))
            {
                return NotRunning<IModemDataConnection>();
            }
        }

        public async Task<FunctionReturnResult<ModemNameLookup>> LookupName(string host, CancellationToken cancellationToken)
        {
            ushort id = (ushort)RandomNumberGenerator.GetInt32(0x10000);
            byte[] query = DnsMessage.CreateQuery(id, host, DnsMessage.TypeA);
            var lookup = new ModemNameLookup();
            try
            {
                var opened = await Ask(Operation.Lookup, query, cancellationToken);
                if (!opened.Success)
                {
                    if (opened.Code is ProxyCodes.Timeout or ProxyCodes.ConnectionFailed) return LookupFailed(lookup);
                    return Failed<ModemNameLookup>(opened);
                }

                byte[] head;
                byte[] message;
                using (var connection = opened.Data!)
                {
                    head = await ReadExact(connection, 6, cancellationToken);
                    message = await ReadExact(connection, BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(4)), cancellationToken);
                }
                lookup.BytesSent += query.Length;
                lookup.BytesReceived += message.Length;

                var reply = DnsMessage.ParseReply(message, id, host, DnsMessage.TypeA);
                if (reply is { IsTruncated: true }) reply = await LookupOverTcp(new IPAddress(head.AsSpan(0, 4)), query, id, host, lookup, cancellationToken);
                if (reply == null || reply.IsTruncated || reply.ResponseCode is not (0 or 3)) return LookupFailed(lookup);

                lookup.Addresses.AddRange(reply.Addresses);
                if (lookup.Addresses.Count > 0) return new FunctionReturnResult<ModemNameLookup> { Success = true, Data = lookup };
                return new FunctionReturnResult<ModemNameLookup> { Code = ProxyCodes.NameNotFound, Message = "The server name does not exist", Data = lookup };
            }
            catch (Exception ex) when (IsRelayGone(ex, cancellationToken))
            {
                return NotRunning<ModemNameLookup>();
            }
        }

        private async Task<DnsReply?> LookupOverTcp(IPAddress server, byte[] query, ushort id, string host, ModemNameLookup lookup, CancellationToken cancellationToken)
        {
            var opened = await OpenConnection(server, 53, cancellationToken);
            if (!opened.Success) return null;

            using var connection = opened.Data!;
            try
            {
                var framed = new byte[query.Length + 2];
                BinaryPrimitives.WriteUInt16BigEndian(framed, (ushort)query.Length);
                query.CopyTo(framed, 2);
                await connection.Write(framed, cancellationToken);
                lookup.BytesSent += framed.Length;

                byte[] length = await ReadExact(connection, 2, cancellationToken);
                byte[] message = await ReadExact(connection, BinaryPrimitives.ReadUInt16BigEndian(length), cancellationToken);
                lookup.BytesReceived += message.Length + 2;
                return DnsMessage.ParseReply(message, id, host, DnsMessage.TypeA);
            }
            catch (Exception ex) when (ex is SocketException or EndOfStreamException)
            {
                return null;
            }
        }

        private async Task<FunctionReturnResult<SocketDataConnection>> Ask(Operation operation, byte[] body, CancellationToken cancellationToken)
        {
            var isolation = _isolation.Check();
            if (!isolation.Success) return new FunctionReturnResult<SocketDataConnection> { Code = isolation.Code, Message = isolation.Message };

            var relay = _getRelay();
            if (relay == null || relay.Token.Length != TokenLength || !IPAddress.IsLoopback(relay.Address.Address)) return NotRunning<SocketDataConnection>();

            var socket = new Socket(relay.Address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            var connection = new SocketDataConnection(socket);
            try
            {
                await socket.ConnectAsync(relay.Address, cancellationToken);
                await connection.Write(CreateRequest(relay.Token, operation, body), cancellationToken);
                byte answer = (await ReadExact(connection, 1, cancellationToken))[0];
                if (answer == 0) return new FunctionReturnResult<SocketDataConnection> { Success = true, Data = connection };

                connection.Dispose();
                var result = new FunctionReturnResult<SocketDataConnection>();
                (result.Code, result.Message) = answer switch
                {
                    1 => (ProxyCodes.ConnectionRefused, "The server refused the connection"),
                    2 => (ProxyCodes.HostUnreachable, "The server cannot be reached"),
                    3 => (ProxyCodes.Timeout, "The server did not answer in time"),
                    5 => (ProxyCodes.AddressRefused, "The proxy does not connect to local or private addresses"),
                    _ => (ProxyCodes.ConnectionFailed, "The connection through the modem failed")
                };
                return result;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        private static byte[] CreateRequest(byte[] token, Operation operation, byte[] body)
        {
            var request = new byte[4 + TokenLength + 3 + body.Length];
            "MTD1"u8.CopyTo(request);
            token.CopyTo(request, 4);
            request[4 + TokenLength] = (byte)operation;
            BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(4 + TokenLength + 1), (ushort)body.Length);
            body.CopyTo(request, 4 + TokenLength + 3);
            return request;
        }

        private static async Task<byte[]> ReadExact(IModemDataConnection connection, int count, CancellationToken cancellationToken)
        {
            var buffer = new byte[count];
            int length = 0;
            while (length < count)
            {
                int read = await connection.Read(buffer.AsMemory(length), cancellationToken);
                if (read == 0) throw new EndOfStreamException();
                length += read;
            }
            return buffer;
        }

        private static bool IsRelayGone(Exception ex, CancellationToken cancellationToken)
        {
            return ex is SocketException or EndOfStreamException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);
        }

        private static FunctionReturnResult<ModemNameLookup> LookupFailed(ModemNameLookup lookup)
        {
            return new FunctionReturnResult<ModemNameLookup> { Code = ProxyCodes.NameLookupFailed, Message = "The mobile network did not answer the name lookup", Data = lookup };
        }

        private static FunctionReturnResult<T> NotRunning<T>()
        {
            return new FunctionReturnResult<T> { Code = ProxyCodes.NoConnection, Message = "The modem has no mobile data connection" };
        }

        private static FunctionReturnResult<T> Failed<T>(FunctionReturnResult<SocketDataConnection> result)
        {
            return new FunctionReturnResult<T> { Code = result.Code, Message = result.Message };
        }
    }
}
