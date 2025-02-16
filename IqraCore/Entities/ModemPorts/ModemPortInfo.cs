namespace IqraCore.Entities.ModemPorts
{
    public class ModemPortInfo<T>
    {
        public string IMEI { get; set; } = string.Empty;
        public string ParentPort { get; set; } = string.Empty;
        public string AudioPort { get; set; } = string.Empty;
        public string ATPort { get; set; } = string.Empty;
        public DateTime LastSeen { get; set; }
        public T ModemManager { get; set; }
    }
}
