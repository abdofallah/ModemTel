using MTCore.Entities.Modem;

using MTCore.Models.Phone.Call;
using System.Text.Json.Serialization;

namespace MTCore.Models.Modem
{
    public class ModemModel
    {
        public string IMEI { get; set; } = string.Empty;
        public string FriendlyName { get; set; } = string.Empty;
        public string? AssignedPhoneNumberId { get; set; } = null;
        public bool IsEnabled { get; set; } = false;
        public DateTime? LastSeenReady { get; set; } = null;
        public DateTime? LastSeenConnected { get; set; } = null;

        // Modem Manager State
        public string? PortId { get; set; } = null;
        public string? Manufacturer { get; set; } = null;
        public string? Model { get; set; } = null;
        public string? Firmware { get; set; } = null;

        [JsonConverter(typeof(JsonStringEnumConverter))]
        public ModemStateEnum State { get; set; } = ModemStateEnum.Unknown;
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public ModemSimStateEnum SimState { get; set; } = ModemSimStateEnum.Unknown;
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public VoiceHelperStateEnum VoiceHelperState { get; set; } = VoiceHelperStateEnum.NotUsed;
        public KeyPressesModel? KeyPresses { get; set; } = null;
        public bool IsSmsFormatRefused { get; set; } = false;
        public SmsStorageModel? SmsStorage { get; set; } = null;
        public string? OperatorName { get; set; } = null;
        public int? SignalStrength { get; set; } = null;
        public bool IsInCall { get; set; } = false;
        public bool IsUSSDSessionActive { get; set; } = false;
        public bool IsUSSDReplyExpected { get; set; } = false;
        public CurrentCallModel? CurrentCall { get; set; } = null;
        public bool Is2GSwitchEnabled { get; set; } = false;
        public bool Is2GSwitchTested { get; set; } = false;
        public bool IsNetworkRestorePending { get; set; } = false;
    }

    public class ModemAssignedNumberModel
    {
        public string CountryCode { get; set; } = string.Empty;
        public string Number { get; set; } = string.Empty;
    }
}
