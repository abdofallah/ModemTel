using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson;

namespace IqraCore.Entities.PhoneNumber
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
        public string ModemIMEI { get; set; } = string.Empty;

        // User ownership
        public string UserId { get; set; } = string.Empty;

        // Status and settings
        public bool IsActive { get; set; } = true;
        public string WebhookUrl { get; set; } = string.Empty;

        // Capabilities
        public bool CanMakeCalls { get; set; } = true;
        public bool CanSendSms { get; set; } = true;
        public bool CanReceiveCalls { get; set; } = true;
        public bool CanReceiveSms { get; set; } = true;

        // Timestamps
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
