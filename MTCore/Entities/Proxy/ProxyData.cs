using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System.Net;
using System.Text.Json.Serialization;

namespace MTCore.Entities.Proxy
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ProxyTypeEnum { Both, Http, Socks5 }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ProxyStateEnum { Off, Unavailable, WaitingForData, Running, StoppedByPlan, Error }

    public static class ProxyCodes
    {
        public const string NotIsolated = "PROXY_NOT_ISOLATED";
        public const string NotSupported = "PROXY_NOT_SUPPORTED";
        public const string ModemDisconnected = "PROXY_MODEM_DISCONNECTED";
        public const string AdapterMissing = "PROXY_ADAPTER_MISSING";
        public const string AdapterDisabled = "PROXY_ADAPTER_DISABLED";
        public const string NoConnection = "PROXY_NO_CONNECTION";
        public const string LinkLost = "PROXY_LINK_LOST";
        public const string ListenFailed = "PROXY_LISTEN_FAILED";
        public const string PlanCheckFailed = "PROXY_PLAN_CHECK_FAILED";
        public const string AddressRefused = "PROXY_ADDRESS_REFUSED";
        public const string NameNotFound = "PROXY_NAME_NOT_FOUND";
        public const string NameLookupFailed = "PROXY_NAME_LOOKUP_FAILED";
        public const string ConnectionRefused = "PROXY_CONNECTION_REFUSED";
        public const string HostUnreachable = "PROXY_HOST_UNREACHABLE";
        public const string NetworkUnreachable = "PROXY_NETWORK_UNREACHABLE";
        public const string Timeout = "PROXY_TIMEOUT";
        public const string ConnectionFailed = "PROXY_CONNECTION_FAILED";

        public static bool IsUnavailable(string? code)
        {
            return code == NotIsolated || code == NotSupported;
        }
    }

    [BsonIgnoreExtraElements]
    public class ProxyConfigData
    {
        [BsonId]
        public string IMEI { get; set; } = string.Empty;
        public bool IsEnabled { get; set; } = false;
        [BsonRepresentation(BsonType.String)]
        public ProxyTypeEnum Type { get; set; } = ProxyTypeEnum.Both;
        public string ListenAddress { get; set; } = "127.0.0.1";
        public int Port { get; set; } = 18080;
        public string? Username { get; set; } = null;
        public string? PasswordHash { get; set; } = null;
        public int MaxConnections { get; set; } = 100;
        public int IdleTimeoutSeconds { get; set; } = 300;
        public List<string> AllowedClients { get; set; } = new List<string>();
        public bool AllowPrivateAddresses { get; set; } = false;
        public string? NameServer { get; set; } = null;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    [BsonIgnoreExtraElements]
    public class ProxyUsageData
    {
        [BsonId]
        public string Id { get; set; } = string.Empty;
        public string IMEI { get; set; } = string.Empty;
        public string? PhoneNumberId { get; set; } = null;
        public DateTime Start { get; set; }
        public long Sent { get; set; } = 0;
        public long Received { get; set; } = 0;
    }

    [BsonIgnoreExtraElements]
    public class ProxyOpenUseData
    {
        [BsonId]
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string PhoneNumberId { get; set; } = string.Empty;
        public long Bytes { get; set; } = 0;
        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    }

    public class ProxyDataAmount
    {
        public long Sent { get; set; } = 0;
        public long Received { get; set; } = 0;
    }

    public class ProxyModemInfo
    {
        public string IMEI { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? PhoneNumberId { get; set; } = null;
    }

    public class ModemNameLookup
    {
        public List<IPAddress> Addresses { get; set; } = new List<IPAddress>();
        public int BytesSent { get; set; } = 0;
        public int BytesReceived { get; set; } = 0;
    }
}
