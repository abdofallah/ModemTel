namespace MTCore.Models.Modem
{
    public class ModemLogListModel
    {
        public List<ModemLogModel> Items { get; set; } = new List<ModemLogModel>();
        public string? NextCursor { get; set; }
    }

    public class ModemLogModel
    {
        public string Id { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; }
        public string? RelatedCommand { get; set; }
        public bool IsUserGenerated { get; set; }
    }
}
