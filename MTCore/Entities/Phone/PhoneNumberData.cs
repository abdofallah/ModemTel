using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson;

namespace MTCore.Entities.PhoneNumber
{
    public class PhoneNumberData
    {
        [BsonId]
        [BsonRepresentation(BsonType.ObjectId)]
        public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

        // Core properties
        public string CountryCode { get; set; } = string.Empty;
        public string Number { get; set; } = string.Empty;
        public string FriendlyName { get; set; } = string.Empty;

        // Associated modem
        public string? ModemIMEI { get; set; } = null;

        // User ownership
        public string UserId { get; set; } = string.Empty;

        // Status and settings
        public bool IsActive { get; set; } = true;

        // Capabilities
        public bool CanMakeCalls { get; set; } = true;
        public bool CanSendSms { get; set; } = true;
        public bool CanReceiveCalls { get; set; } = true;
        public bool CanReceiveSms { get; set; } = true;

        // Old WebhookUrl, maybe rename or keep for backward compatibility for SMS, etc.
        public string? WebhookUrl { get; set; } // General webhook for SMS, old call events
        public string WebhookMethod { get; set; } = "POST";

        // New fields for TwiML-like call handling (ModemTelML)
        public string? VoiceUrl { get; set; } // URL ModemTel calls for ModemTelML on incoming voice call
        public string VoiceMethod { get; set; } = "POST"; // "GET" or "POST"

        public string? VoiceFallbackUrl { get; set; } // Optional: URL if primary VoiceUrl fails
        public string VoiceFallbackMethod { get; set; } = "POST";

        public string? StatusCallbackUrl { get; set; } // URL for asynchronous call status updates (completed, failed, etc.)
        public string StatusCallbackMethod { get; set; } = "POST";

        // Timestamps
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
