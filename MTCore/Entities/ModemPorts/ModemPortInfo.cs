namespace MTCore.Entities.ModemPorts
{
    public class ModemPortInfo
    {
        public string IMEI { get; set; } = string.Empty;
        public string ParentPort { get; set; } = string.Empty;
        public string AudioPort { get; set; } = string.Empty;
        public string ATPort { get; set; } = string.Empty;
        public DateTime LastSeen { get; set; }
    }
}
