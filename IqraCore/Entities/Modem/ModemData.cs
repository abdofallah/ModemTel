namespace IqraCore.Entities.Modem
{
    public class ModemData
    {
        public string Id { get; set; } = string.Empty;
        public string IMEI { get; set; } = string.Empty;
        public string FriendlyName { get; set; } = string.Empty;
        public ModemAssignedNumberData AssignedNumber { get; set; } = new ModemAssignedNumberData();
        public bool IsEnabled { get; set; } = false;
        public bool IsReady { get; set; } = false;
        public bool IsConnected { get; set; } = false;
        public DateTime LastSeenReady { get; set; }
        public DateTime LastSeenConnected { get; set; }
    }

    public class ModemAssignedNumberData
    { 
        public string CountryCode { get; set; } = string.Empty;
        public string Number { get; set; } = string.Empty;
    }
}
