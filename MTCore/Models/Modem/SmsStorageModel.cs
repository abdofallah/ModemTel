namespace MTCore.Models.Modem
{
    public class SmsStorageModel
    {
        public string Storage { get; set; } = string.Empty;
        public int Used { get; set; }
        public int Total { get; set; }
        public int OldCount { get; set; }
        public int WaitingCount { get; set; }
        public string Level { get; set; } = "Fine";
    }
}