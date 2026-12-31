using MTCore.Entities.Proxy;

namespace MTCore.Models.Proxy
{
    public class ProxyModel
    {
        public string Imei { get; set; } = string.Empty;
        public string ModemName { get; set; } = string.Empty;
        public string? PhoneNumberId { get; set; } = null;
        public ProxySettingsModel Settings { get; set; } = new ProxySettingsModel();
        public ProxyStatusModel Status { get; set; } = new ProxyStatusModel();
        public ProxyDataAmount? DataToday { get; set; } = null;
        public ProxyDataAmount? DataThisCycle { get; set; } = null;
        public DateTime? CycleStart { get; set; } = null;
    }

    public class ProxySettingsModel
    {
        public bool IsEnabled { get; set; } = false;
        public ProxyTypeEnum Type { get; set; } = ProxyTypeEnum.Both;
        public string ListenAddress { get; set; } = "127.0.0.1";
        public int Port { get; set; } = 18080;
        public string? Username { get; set; } = null;
        public bool HasPassword { get; set; } = false;
        public int MaxConnections { get; set; } = 100;
        public int IdleTimeoutSeconds { get; set; } = 300;
        public List<string> AllowedClients { get; set; } = new List<string>();
        public bool AllowPrivateAddresses { get; set; } = false;
        public string? NameServer { get; set; } = null;
    }

    public class ProxySaveModel
    {
        public bool IsEnabled { get; set; } = false;
        public ProxyTypeEnum Type { get; set; } = ProxyTypeEnum.Both;
        public string? ListenAddress { get; set; } = "127.0.0.1";
        public int Port { get; set; } = 18080;
        public string? Username { get; set; } = null;
        public string? Password { get; set; } = null;
        public int MaxConnections { get; set; } = 100;
        public int IdleTimeoutSeconds { get; set; } = 300;
        public List<string>? AllowedClients { get; set; } = null;
        public bool AllowPrivateAddresses { get; set; } = false;
        public string? NameServer { get; set; } = null;
    }

    public class ProxyStatusModel
    {
        public ProxyStateEnum State { get; set; } = ProxyStateEnum.Off;
        public string? Code { get; set; } = null;
        public string? Message { get; set; } = null;
        public int ActiveConnections { get; set; } = 0;
        public DateTime? StartedAt { get; set; } = null;
        public long BytesSent { get; set; } = 0;
        public long BytesReceived { get; set; } = 0;
    }
}
