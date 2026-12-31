using System.Text.Json.Serialization;

namespace MTCore.Entities.Webhook
{
    public class MessageWebhookPayload
    {
        public string MessageId { get; set; } = string.Empty;
        public string PhoneNumberId { get; set; } = string.Empty;
        public string From { get; set; } = string.Empty;
        public string To { get; set; } = string.Empty;
        public string Body { get; set; } = string.Empty;
        public bool IsIncomplete { get; set; } = false;
        public int PartsReceived { get; set; } = 1;
        public int PartsExpected { get; set; } = 1;
        public bool HasUnreadableText { get; set; } = false;
        public string MessageStatus { get; set; } = string.Empty;
        public string Direction { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ErrorInfo { get; set; }
    }

    public class PlanWebhookPayload
    {
        public string Event { get; set; } = string.Empty;
        public string PhoneNumberId { get; set; } = string.Empty;
        public string PhoneNumberName { get; set; } = string.Empty;
        public string PlanName { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string? Code { get; set; }
        public string? BundleId { get; set; }
        public string? BundleName { get; set; }
        public long? Remaining { get; set; }
        public string? Unit { get; set; }
        public bool IsLocalOnly { get; set; }
        public decimal? Credit { get; set; }
        public DateTime? CycleStart { get; set; }
        public DateTime? CycleEnd { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    }
}
