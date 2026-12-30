namespace MTCore.Models.Modem
{
    public class ModemLogsRequestModel
    {
        public DateTime? Since { get; set; }
        public DateTime? Until { get; set; }
        public int MaxLogs { get; set; } = 100;
        public string? Cursor { get; set; }
    }
}
