using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson;

namespace IqraCore.Entities.Webhook
{
    public class WebhookDeliveryData
    {
        [BsonId]
        [BsonRepresentation(BsonType.ObjectId)]
        public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

        public string WebhookId { get; set; } = string.Empty;
        public WebhookEventTypeEnum EventType { get; set; }

        public string Payload { get; set; } = string.Empty;
        public int StatusCode { get; set; }
        public string Response { get; set; } = string.Empty;

        public bool Success { get; set; }
        public int RetryCount { get; set; } = 0;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? DeliveredAt { get; set; }
    }
}
