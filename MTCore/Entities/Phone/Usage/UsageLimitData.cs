using MongoDB.Bson.Serialization.Attributes;

namespace MTCore.Entities.Phone.Usage
{
    [BsonIgnoreExtraElements]
    public class UsageLimitData
    {
        [BsonId]
        public string PhoneNumberId { get; set; } = string.Empty;

        public bool IsEnabled { get; set; } = false;
        public int LimitMinutes { get; set; } = 0;
        public UsagePeriodEnum Period { get; set; } = UsagePeriodEnum.Monthly;
        public int PeriodStartDay { get; set; } = 1;
        public bool CountInbound { get; set; } = false;
        public bool CountOutbound { get; set; } = true;
        public bool RoundUpToMinute { get; set; } = true;
        public List<int> WarningThresholds { get; set; } = new List<int> { 80, 95 };
        public bool BlockOutgoingAtLimit { get; set; } = false;
        public string? WebhookUrl { get; set; } = null;
        public List<string> NotifyEmails { get; set; } = new List<string>();

        public DateTime? LastResetAt { get; set; } = null;
        public DateTime? NotifiedPeriodStart { get; set; } = null;
        public int NotifiedPercent { get; set; } = 0;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    public enum UsagePeriodEnum
    {
        Daily,
        Weekly,
        Monthly,
        Total
    }
}
