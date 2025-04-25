using MTCore.Entities.Enums;

namespace MTCore.Entities.ModemPorts
{
    public class ModemPortInfo
    {
        public string IMEI { get; set; } = string.Empty;
        public string ParentIdentifier { get; set; } = string.Empty;
        public string AudioPort { get; set; } = string.Empty;
        public string ATPort { get; set; } = string.Empty;
        public ModemTypeEnum ModemType { get; set; } = ModemTypeEnum.Unknown;
    }
}
