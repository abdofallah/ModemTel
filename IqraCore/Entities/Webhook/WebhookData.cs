using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson;

namespace IqraCore.Entities.Webhook
{
    public class WebhookData
    {
        [BsonId]
        [BsonRepresentation(BsonType.ObjectId)]
        public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

        public string PhoneNumberId { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public List<WebhookEventTypeEnum> EventTypes { get; set; } = new List<WebhookEventTypeEnum>();

        public string Secret { get; set; } = string.Empty;
        public bool IsActive { get; set; } = true;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

}
