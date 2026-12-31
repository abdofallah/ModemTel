using MongoDB.Bson.Serialization.Attributes;

namespace MTCore.Entities.App
{
    [BsonIgnoreExtraElements]
    public class AppSettingsData
    {
        public int? ModemLogRetentionDays { get; set; } = null;
        public int? RecordingRetentionDays { get; set; } = null;
        public string? NotificationWebhookUrl { get; set; } = null;
        public List<string> NotificationEmails { get; set; } = new List<string>();
    }
}
