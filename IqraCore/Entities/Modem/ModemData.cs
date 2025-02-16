namespace IqraCore.Entities.Modem
{
    public class ModemData
    {
        public string Id { get; set; } = string.Empty;
        public string IMEI { get; set; } = string.Empty;
        public string FriendlyName { get; set; } = string.Empty;
        public string AssignedNumber { get; set; } = string.Empty;
        public bool IsEnabled { get; set; } = false;
        public bool IsReady { get; set; } = false;
        public bool IsConnected { get; set; } = false;
        public DateTime LastSeenReady { get; set; }
        public DateTime LastSeenConnected { get; set; }
    }
}
