namespace IqraCore.Models.Phone.Call
{
    public class CallResponseModel
    {
        public string Id { get; set; } = string.Empty;
        public string PhoneNumberId { get; set; } = string.Empty;
        public string From { get; set; } = string.Empty;
        public string To { get; set; } = string.Empty;
        public string Direction { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string StartTime { get; set; } = string.Empty;
        public string AnsweredTime { get; set; } = string.Empty;
        public string EndTime { get; set; } = string.Empty;
        public int? DurationSeconds { get; set; }
        public MediaSessionModel MediaSession { get; set; }
    }
}
