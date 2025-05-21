using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson;

namespace MTCore.Entities.Phone.Call
{
    public class CallSessionData
    {
        [BsonId]
        [BsonRepresentation(BsonType.ObjectId)]
        public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

        public string PhoneNumberId { get; set; } = string.Empty;
        public string ModemIMEI { get; set; } = string.Empty;

        public string From { get; set; } = string.Empty;
        public string To { get; set; } = string.Empty;

        public CallDirectionEnum Direction { get; set; }
        public CallStatusEnum Status { get; set; } = CallStatusEnum.Queued;

        public DateTime StartTime { get; set; } = DateTime.UtcNow;
        public DateTime? AnsweredTime { get; set; }
        public DateTime? EndTime { get; set; }

        public int? DurationSeconds { get; set; }

        // Media session details
        public string? ClientStreamUrl { get; set; } = string.Empty;
        public string? ClientStreamToken { get; set; } = string.Empty;
        public string? StatusCallbackUrl { get; set; } = string.Empty;

        // Administrative
        public string ApiKeyId { get; set; } = string.Empty;

        // Logs
        public List<string> Logs { get; set; } = new List<string>();
    }
}
