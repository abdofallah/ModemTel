using MongoDB.Bson.Serialization.Attributes;

namespace MTCore.Entities.App
{
    [BsonIgnoreExtraElements]
    public class AppInformationData
    {
        public string Version { get; set; } = string.Empty;
        public bool IsInitalized { get; set; } = false;
        public bool ShareTelemetry { get; set; } = false;
        public DateTime? TelemetryChosenAt { get; set; } = null;

        [BsonIgnore]
        public bool IsTelemetryAccepted => ShareTelemetry && TelemetryChosenAt != null;
    }
}
