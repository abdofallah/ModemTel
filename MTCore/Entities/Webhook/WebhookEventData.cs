using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace MTCore.Entities.Webhook
{
    public enum WebhookEventKindEnum { Call, MessageReceived, MessageStatus, Plan, Notification }

    [BsonIgnoreExtraElements]
    public class WebhookEventData
    {
        [BsonId]
        [BsonRepresentation(BsonType.ObjectId)]
        public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

        [BsonRepresentation(BsonType.String)]
        public WebhookEventKindEnum Kind { get; set; }
        public string SubjectId { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string? PhoneNumberId { get; set; } = null;
        public string? Url { get; set; } = null;
        public string? Json { get; set; } = null;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime NextTryAt { get; set; } = DateTime.UtcNow;
        public int Tries { get; set; } = 0;
    }
}
