using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace MTCore.Entities.Notification
{
    [BsonIgnoreExtraElements]
    public class NotificationData
    {
        [BsonId]
        [BsonRepresentation(BsonType.ObjectId)]
        public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

        public string Type { get; set; } = string.Empty;
        public string Severity { get; set; } = "info";
        public string Title { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string? PhoneNumberId { get; set; } = null;
        public string? Link { get; set; } = null;
        public bool IsRead { get; set; } = false;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string WebhookStatus { get; set; } = "none";
        public string EmailStatus { get; set; } = "none";
    }
}
