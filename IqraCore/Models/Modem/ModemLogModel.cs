namespace IqraCore.Models.Modem
{
    public class ModemLogModel
    {
        public string Type { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; }
        public string? RelatedCommand { get; set; }
        public bool IsUserGenerated { get; set; }
    }
}
