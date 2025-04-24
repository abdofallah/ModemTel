using MTCore.Entities.Enums;
using MTCore.Entities.Modem.Quectel;

namespace MTCore.Entities.Modem
{
    public class DetectedModemHardwareInfo
    {
        public string ParentIdentifier { get; set; } = string.Empty;
        public ModemTypeEnum ModemType { get; set; } = ModemTypeEnum.Unknown;
        public string AtPort { get; set; } = string.Empty;     
        public string? NmeaPort { get; set; }
        public string? DiagnosticPort { get; set; }

        public string? AudioPort { get; set; } // For serial audio modems
        public QuectelUacInfo? UacInfo { get; set; } // For UAC audio modems
    }
}
