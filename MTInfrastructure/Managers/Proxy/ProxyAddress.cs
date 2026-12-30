using System.Net;
using System.Net.Sockets;

namespace MTInfrastructure.Managers.Proxy
{
    public static class ProxyAddress
    {
        private static readonly IPNetwork[] RefusedNetworks = new[]
        {
            "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12",
            "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16", "198.18.0.0/15", "198.51.100.0/24",
            "203.0.113.0/24", "224.0.0.0/4", "240.0.0.0/4",
            "::/96", "64:ff9b:1::/48", "100::/64", "2001::/23", "2001:db8::/32", "3fff::/20", "5f00::/16",
            "fc00::/7", "fe80::/10", "fec0::/10", "ff00::/8"
        }.Select(IPNetwork.Parse).ToArray();

        private static readonly IPNetwork Nat64 = IPNetwork.Parse("64:ff9b::/96");
        private static readonly IPNetwork SixToFour = IPNetwork.Parse("2002::/16");

        public static bool IsPublic(IPAddress address)
        {
            address = Normalize(address);
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                byte[] bytes = address.GetAddressBytes();
                if (Nat64.Contains(address)) return IsPublic(new IPAddress(bytes.AsSpan(12, 4)));
                if (SixToFour.Contains(address)) return IsPublic(new IPAddress(bytes.AsSpan(2, 4)));
            }
            return !RefusedNetworks.Any(n => n.Contains(address));
        }

        public static IPAddress Normalize(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6) return address.MapToIPv4();
            return address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0 ? new IPAddress(address.GetAddressBytes()) : address;
        }

        public static bool IsLocalName(string host)
        {
            string name = host.TrimEnd('.');
            return name.Equals("localhost", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsValidName(string host)
        {
            string name = host.EndsWith('.') ? host[..^1] : host;
            return name.Length is > 0 and <= 253
                && name.Split('.').All(label => label.Length is > 0 and <= 63 && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'));
        }

        public static bool TryParseEndpoint(string text, int? defaultPort, out string host, out int port)
        {
            host = string.Empty;
            port = defaultPort ?? 0;

            int portSeparator;
            if (text.StartsWith('['))
            {
                int end = text.IndexOf(']');
                if (end < 0 || !IPAddress.TryParse(text[1..end], out var address) || address.AddressFamily != AddressFamily.InterNetworkV6) return false;
                host = Normalize(address).ToString();
                portSeparator = end + 1;
                if (portSeparator < text.Length && text[portSeparator] != ':') return false;
            }
            else
            {
                portSeparator = text.IndexOf(':');
                if (portSeparator < 0) portSeparator = text.Length;
                host = text[..portSeparator];
                if (!IsValidName(host)) return false;
            }

            if (portSeparator >= text.Length) return defaultPort != null;
            string portText = text[(portSeparator + 1)..];
            return portText.Length is > 0 and <= 5 && portText.All(char.IsAsciiDigit) && int.TryParse(portText, out port) && port is > 0 and <= 65535;
        }

        public static bool TryParseClients(IEnumerable<string> texts, out List<IPNetwork> networks)
        {
            networks = new List<IPNetwork>();
            foreach (string text in texts)
            {
                if (IPAddress.TryParse(text, out var address))
                {
                    address = Normalize(address);
                    networks.Add(new IPNetwork(address, address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128));
                }
                else if (IPNetwork.TryParse(text, out var network))
                {
                    networks.Add(network);
                }
                else
                {
                    return false;
                }
            }
            return true;
        }
    }
}
