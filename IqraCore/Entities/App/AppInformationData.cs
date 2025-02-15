using MongoDB.Bson.Serialization.Attributes;

namespace IqraCore.Entities.App
{
    [BsonIgnoreExtraElements]
    public class AppInformationData
    {
        public string Version { get; set; } = string.Empty;
        public bool IsInitalized { get; set; } = false;
        public bool ShareTelemetry { get; set; } = true;
    }
}
