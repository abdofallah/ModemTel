namespace IqraCore.Entities.Modem
{
    public class ModemSmsData
    {
        public string PhoneNumber { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; }
        public bool IsRead { get; set; }
        public int Index { get; set; }
    }
}
