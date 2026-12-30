using MTCore.Entities.Helpers;
using MTCore.Entities.Proxy;
using MTCore.Interfaces.Proxy;
using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace MTInfrastructure.Managers.Proxy.DataPath
{
    [SupportedOSPlatform("windows")]
    public class WindowsAdapterDataPath : IModemDataPath
    {
        private const SocketOptionName UnicastInterface = (SocketOptionName)31;
        private const int DnsAttempts = 2;
        private static readonly TimeSpan DnsTimeout = TimeSpan.FromSeconds(3);

        private readonly Func<FunctionReturnResult<string>> _findAdapterId;
        private readonly IAdapterIsolation _isolation;
        private readonly List<IPEndPoint>? _dnsServers;

        public WindowsAdapterDataPath(Func<FunctionReturnResult<string>> findAdapterId, IAdapterIsolation isolation, List<IPEndPoint>? dnsServers = null)
        {
            _findAdapterId = findAdapterId;
            _isolation = isolation;
            _dnsServers = dnsServers;
        }

        public Task<FunctionReturnResult> CheckAvailable(CancellationToken cancellationToken)
        {
            var adapter = GetAdapter();
            return Task.FromResult(new FunctionReturnResult { Success = adapter.Success, Code = adapter.Code, Message = adapter.Message });
        }

        public bool OwnsAddress(IPAddress address)
        {
            var adapterId = _findAdapterId();
            if (!adapterId.Success) return false;

            var adapter = FindInterface(adapterId.Data!);
            return adapter != null && adapter.GetIPProperties().UnicastAddresses.Any(a => ProxyAddress.Normalize(a.Address).Equals(ProxyAddress.Normalize(address)));
        }

        public async Task<FunctionReturnResult<IModemDataConnection>> OpenConnection(IPAddress address, int port, CancellationToken cancellationToken)
        {
            var result = new FunctionReturnResult<IModemDataConnection>();

            var adapter = GetAdapter();
            if (!adapter.Success)
            {
                result.Code = adapter.Code;
                result.Message = adapter.Message;
                return result;
            }

            Socket? socket = null;
            try
            {
                socket = CreateSocket(adapter.Data!, address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                socket.NoDelay = true;
                await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken);

                result.Data = new SocketDataConnection(socket);
                result.Success = true;
                return result;
            }
            catch (SocketException ex)
            {
                socket?.Dispose();
                (result.Code, result.Message) = ex.SocketErrorCode switch
                {
                    SocketError.ConnectionRefused => (ProxyCodes.ConnectionRefused, "The server refused the connection"),
                    SocketError.HostUnreachable => (ProxyCodes.HostUnreachable, "The server cannot be reached"),
                    SocketError.TimedOut => (ProxyCodes.Timeout, "The server did not answer in time"),
                    SocketError.NetworkUnreachable or SocketError.AddressNotAvailable or SocketError.NetworkDown => (ProxyCodes.NetworkUnreachable, "The modem has no connection to this address"),
                    _ => (ProxyCodes.ConnectionFailed, "The connection through the modem failed")
                };
                return result;
            }
            catch
            {
                socket?.Dispose();
                throw;
            }
        }

        public async Task<FunctionReturnResult<ModemNameLookup>> LookupName(string host, CancellationToken cancellationToken)
        {
            var result = new FunctionReturnResult<ModemNameLookup>();

            var adapter = GetAdapter();
            if (!adapter.Success)
            {
                result.Code = adapter.Code;
                result.Message = adapter.Message;
                return result;
            }

            result.Data = new ModemNameLookup();
            var servers = _dnsServers ?? adapter.Data!.DnsServers.Select(a => new IPEndPoint(a, 53)).ToList();
            var types = adapter.Data!.IPv6 == null ? new[] { DnsMessage.TypeA } : new[] { DnsMessage.TypeA, DnsMessage.TypeAaaa };
            bool hasAnswer = false;

            foreach (ushort type in types)
            {
                var reply = await Query(adapter.Data!, servers, host, type, result.Data, cancellationToken);
                if (reply == null) continue;

                hasAnswer = true;
                result.Data.Addresses.AddRange(reply.Addresses);
                if (result.Data.Addresses.Count > 0) break;
            }

            if (result.Data.Addresses.Count > 0)
            {
                result.Success = true;
                return result;
            }

            result.Code = hasAnswer ? ProxyCodes.NameNotFound : ProxyCodes.NameLookupFailed;
            result.Message = hasAnswer ? "The server name does not exist" : "The mobile network did not answer the name lookup";
            return result;
        }

        private static async Task<DnsReply?> Query(AdapterBinding adapter, List<IPEndPoint> servers, string host, ushort type, ModemNameLookup lookup, CancellationToken cancellationToken)
        {
            for (int attempt = 0; attempt < DnsAttempts; attempt++)
            {
                foreach (var server in servers)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(DnsTimeout);
                    try
                    {
                        var reply = await QueryServer(adapter, server, host, type, false, lookup, timeout.Token);
                        if (reply.IsTruncated) reply = await QueryServer(adapter, server, host, type, true, lookup, timeout.Token);
                        if (reply.ResponseCode is 0 or 3) return reply;
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { /* Ignore */ }
                    catch (SocketException) { /* Ignore */ }
                    catch (InvalidDataException) { /* Ignore */ }
                }
            }
            return null;
        }

        private static async Task<DnsReply> QueryServer(AdapterBinding adapter, IPEndPoint server, string host, ushort type, bool useTcp, ModemNameLookup lookup, CancellationToken cancellationToken)
        {
            ushort id = (ushort)RandomNumberGenerator.GetInt32(0x10000);
            byte[] query = DnsMessage.CreateQuery(id, host, type);

            using var socket = useTcp
                ? CreateSocket(adapter, server.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                : CreateSocket(adapter, server.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            await socket.ConnectAsync(server, cancellationToken);

            if (useTcp)
            {
                var connection = new SocketDataConnection(socket);
                var framed = new byte[query.Length + 2];
                BinaryPrimitives.WriteUInt16BigEndian(framed, (ushort)query.Length);
                query.CopyTo(framed, 2);
                await connection.Write(framed, cancellationToken);
                lookup.BytesSent += framed.Length;

                byte[] length = await ReadExact(connection, 2, cancellationToken);
                byte[] message = await ReadExact(connection, BinaryPrimitives.ReadUInt16BigEndian(length), cancellationToken);
                lookup.BytesReceived += message.Length + 2;
                var tcpReply = DnsMessage.ParseReply(message, id, host, type);
                return tcpReply == null || tcpReply.IsTruncated ? throw new InvalidDataException() : tcpReply;
            }

            await socket.SendAsync(query, SocketFlags.None, cancellationToken);
            lookup.BytesSent += query.Length;
            var buffer = new byte[4096];
            while (true)
            {
                int count = await socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, cancellationToken);
                lookup.BytesReceived += count;
                var reply = DnsMessage.ParseReply(buffer.AsSpan(0, count), id, host, type);
                if (reply != null) return reply;
            }
        }

        private static async Task<byte[]> ReadExact(SocketDataConnection connection, int count, CancellationToken cancellationToken)
        {
            var buffer = new byte[count];
            int length = 0;
            while (length < count)
            {
                int read = await connection.Read(buffer.AsMemory(length), cancellationToken);
                if (read == 0) throw new InvalidDataException();
                length += read;
            }
            return buffer;
        }

        private static Socket CreateSocket(AdapterBinding adapter, AddressFamily family, SocketType type, ProtocolType protocol)
        {
            var local = family == AddressFamily.InterNetwork ? adapter.IPv4 : adapter.IPv6;
            if (local == null) throw new SocketException((int)SocketError.NetworkUnreachable);

            var socket = new Socket(family, type, protocol);
            try
            {
                if (family == AddressFamily.InterNetwork)
                {
                    socket.SetSocketOption(SocketOptionLevel.IP, UnicastInterface, IPAddress.HostToNetworkOrder(adapter.IPv4Index));
                }
                else
                {
                    socket.SetSocketOption(SocketOptionLevel.IPv6, UnicastInterface, adapter.IPv6Index);
                }
                socket.Bind(new IPEndPoint(local, 0));
                return socket;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        private FunctionReturnResult<AdapterBinding> GetAdapter()
        {
            var result = new FunctionReturnResult<AdapterBinding>();

            var isolation = _isolation.Check();
            if (!isolation.Success)
            {
                result.Code = isolation.Code;
                result.Message = isolation.Message;
                return result;
            }

            var adapterId = _findAdapterId();
            if (!adapterId.Success)
            {
                result.Code = adapterId.Code;
                result.Message = adapterId.Message;
                return result;
            }

            var adapter = FindInterface(adapterId.Data!);
            if (adapter == null)
            {
                result.Code = ProxyCodes.AdapterMissing;
                result.Message = "The modem's network adapter was not found";
                return result;
            }

            var properties = adapter.GetIPProperties();
            var binding = new AdapterBinding { DnsServers = properties.DnsAddresses.Where(a => !a.IsIPv6SiteLocal).ToList() };
            if (adapter.Supports(NetworkInterfaceComponent.IPv4))
            {
                binding.IPv4Index = properties.GetIPv4Properties().Index;
                binding.IPv4 = GetAddress(properties, AddressFamily.InterNetwork);
            }
            if (adapter.Supports(NetworkInterfaceComponent.IPv6))
            {
                binding.IPv6Index = properties.GetIPv6Properties().Index;
                binding.IPv6 = GetAddress(properties, AddressFamily.InterNetworkV6);
            }

            if (adapter.OperationalStatus != OperationalStatus.Up || (binding.IPv4 == null && binding.IPv6 == null))
            {
                result.Code = ProxyCodes.NoConnection;
                result.Message = "The modem has no mobile data connection";
                return result;
            }

            result.Success = true;
            result.Data = binding;
            return result;
        }

        private static IPAddress? GetAddress(IPInterfaceProperties properties, AddressFamily family)
        {
            return properties.UnicastAddresses
                .Where(a => a.Address.AddressFamily == family && a.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred)
                .Select(a => a.Address)
                .FirstOrDefault(a => !a.IsIPv6LinkLocal && !(family == AddressFamily.InterNetwork && a.GetAddressBytes() is [169, 254, ..]));
        }

        private static NetworkInterface? FindInterface(string id)
        {
            return NetworkSnapshot.Get().Interfaces.FirstOrDefault(n => n.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        }

        private class AdapterBinding
        {
            public int IPv4Index { get; set; }
            public int IPv6Index { get; set; }
            public IPAddress? IPv4 { get; set; }
            public IPAddress? IPv6 { get; set; }
            public List<IPAddress> DnsServers { get; set; } = new List<IPAddress>();
        }
    }
}
