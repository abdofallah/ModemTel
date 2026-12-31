using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson;

namespace MTCore.Entities.Phone.Message
{
    [BsonIgnoreExtraElements]
    public class MessageData
    {
        [BsonId]
        [BsonRepresentation(BsonType.ObjectId)]
        public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

        public string PhoneNumberId { get; set; } = string.Empty;
        public string ModemIMEI { get; set; } = string.Empty;

        public string From { get; set; } = string.Empty;
        public string To { get; set; } = string.Empty;

        public string Body { get; set; } = string.Empty;
        public bool IsIncomplete { get; set; } = false;
        public int PartsReceived { get; set; } = 1;
        public int PartsExpected { get; set; } = 1;
        public bool HasUnreadableText { get; set; } = false;

        public MessageDirectionEnum Direction { get; set; }
        public MessageStatusEnum Status { get; set; } = MessageStatusEnum.Queued;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? SentAt { get; set; }
        public DateTime? DeliveredAt { get; set; }

        // Administrative
        public string ApiKeyId { get; set; } = string.Empty;
        public string ErrorMessage { get; set; } = string.Empty;

        [BsonIgnoreIfNull]
        public string? StatusCallbackUrl { get; set; } = null;
    }
}
