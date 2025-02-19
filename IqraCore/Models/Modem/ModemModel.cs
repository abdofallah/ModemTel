using IqraCore.Entities.Modem;

namespace IqraCore.Models.Modem
{
    public class ModemModel
    {
        public string IMEI { get; set; } = string.Empty;
        public string FriendlyName { get; set; } = string.Empty;
        public ModemAssignedNumberModel AssignedNumber { get; set; } = new ModemAssignedNumberModel();
        public bool IsEnabled { get; set; } = false;
        public DateTime? LastSeenReady { get; set; } = null;
        public DateTime? LastSeenConnected { get; set; } = null;

        // Modem Manager State
        public string? PortId { get; set; } = null;
        public ModemStateEnum State { get; set; } = ModemStateEnum.Unknown;
        public ModemSimStateEnum SimState { get; set; } = ModemSimStateEnum.Unknown;
        public string? OperatorName { get; set; } = null;
        public int? SignalStrength { get; set; } = null;
        public bool IsInCall { get; set; } = false;
        public bool IsUSSDSessionActive { get; set; } = false;
    }

    public class ModemAssignedNumberModel
    {
        public string CountryCode { get; set; } = string.Empty;
        public string Number { get; set; } = string.Empty;
    }
}
