using System.Text.Json.Serialization;

namespace MTCore.Entities.Webhook
{
    public class WebhookStatusPayload
    {
        public string CallId { get; set; } = string.Empty;
        public string From { get; set; } = string.Empty;
        public string To { get; set; } = string.Empty;
        public string CallStatus { get; set; } = string.Empty;
        public string Direction { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Duration { get; set; } // Call duration in seconds

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? AudioSampleRate { get; set; } // Stream audio rate in Hz

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ErrorCode { get; set; } // If CallStatus is failed
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ErrorInfo { get; set; } // More details on the error
    }
}
