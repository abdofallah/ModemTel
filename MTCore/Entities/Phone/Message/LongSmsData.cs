using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace MTCore.Entities.Phone.Message
{
    [BsonIgnoreExtraElements]
    public class LongSmsData
    {
        [BsonId]
        [BsonRepresentation(BsonType.ObjectId)]
        public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

        public string ModemIMEI { get; set; } = string.Empty;
        public string Sender { get; set; } = string.Empty;
        public int Reference { get; set; }
        public bool IsLongReference { get; set; }
        public int PartCount { get; set; }
        public List<LongSmsPartData> Parts { get; set; } = new List<LongSmsPartData>();
        public DateTime FirstPartAt { get; set; }
        public DateTime LastPartAt { get; set; }
        public string MessageId { get; set; } = ObjectId.GenerateNewId().ToString();
        public bool IsStored { get; set; } = false;
        public bool IsComplete { get; set; } = false;
    }

    [BsonIgnoreExtraElements]
    public class LongSmsPartData
    {
        public int Number { get; set; }
        public byte[]? Text { get; set; } = null;
        public byte[] Hash { get; set; } = Array.Empty<byte>();
        public bool HasUnreadableText { get; set; } = false;
    }
}