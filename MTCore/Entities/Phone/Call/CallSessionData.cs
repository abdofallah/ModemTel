using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson;
using MTCore.Entities.PhoneNumber;

namespace MTCore.Entities.Phone.Call
{
    [BsonIgnoreExtraElements]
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
        public DateTime? AnsweredTime { get; set; } = null;
        public DateTime? EndTime { get; set; } = null;

        public int? DurationSeconds { get; set; } = null;

        // Media session details
        public int AudioSampleRate { get; set; } = 8000;
        public string? ClientStreamUrl { get; set; } = null;
        public string? StatusCallbackUrl { get; set; } = null;

        [BsonIgnoreIfNull]
        public string? PlanCode { get; set; } = null;

        [BsonIgnoreIfNull]
        public PhoneNumberRecordingData? Recording { get; set; } = null;

        // Logs
        public List<string> Logs { get; set; } = new List<string>();
    }
}
