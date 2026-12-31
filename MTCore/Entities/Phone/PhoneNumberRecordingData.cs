using MongoDB.Bson.Serialization.Attributes;

namespace MTCore.Entities.PhoneNumber
{
    [BsonIgnoreExtraElements]
    public class PhoneNumberRecordingData
    {
        public bool Incoming { get; set; }
        public bool Outgoing { get; set; }
        public RecordingAnnouncementData Announcement { get; set; } = new RecordingAnnouncementData();
    }

    [BsonIgnoreExtraElements]
    public class RecordingAnnouncementData
    {
        public bool IsEnabled { get; set; }
        public string Text { get; set; } = string.Empty;
        public string? Voice { get; set; } = null;
    }
}
