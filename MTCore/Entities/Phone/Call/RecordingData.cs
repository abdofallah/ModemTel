using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace MTCore.Entities.Phone.Call
{
    [BsonIgnoreExtraElements]
    public class RecordingData
    {
        [BsonId]
        [BsonRepresentation(BsonType.ObjectId)]
        public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

        public string CallId { get; set; } = string.Empty;
        public string PhoneNumberId { get; set; } = string.Empty;
        public string ModemIMEI { get; set; } = string.Empty;
        public CallDirectionEnum Direction { get; set; }
        public string RemoteNumber { get; set; } = string.Empty;

        public RecordingStatusEnum Status { get; set; } = RecordingStatusEnum.Recording;
        public bool IsComplete { get; set; } = false;
        public string? Message { get; set; } = null;

        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
        public DateTime? EndedAt { get; set; } = null;
        public DateTime? DeletedAt { get; set; } = null;

        public int DurationSeconds { get; set; }
        public long SizeBytes { get; set; }
        public int SampleRate { get; set; } = 8000;
    }
}
