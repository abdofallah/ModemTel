using MongoDB.Bson.Serialization.Attributes;

namespace MTCore.Entities.Phone.Message
{
    [BsonIgnoreExtraElements]
    public class SmsInboxData
    {
        [BsonId]
        public string StorageId { get; set; } = string.Empty;
        public string CardHash { get; set; } = string.Empty;
        public List<SmsInboxMark> Old { get; set; } = new List<SmsInboxMark>();
        public List<SmsInboxMark> Saved { get; set; } = new List<SmsInboxMark>();
        public List<string>? StoragesBefore { get; set; } = null;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    public record SmsInboxMark(int Index, string Hash);
}