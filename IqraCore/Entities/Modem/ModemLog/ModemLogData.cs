namespace IqraCore.Entities.Modem.Log
{
    public class ModemLogData
    {
        public string Id { get; set; } = string.Empty;
        public string ModemIMEI { get; set; } = string.Empty;
        public ModemLogTypeEnum Type { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; }
        public string? RelatedCommand { get; set; }
        public bool IsUserGenerated { get; set; }
    }
}
