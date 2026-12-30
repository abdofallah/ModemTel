using MongoDB.Bson.Serialization.Attributes;

namespace MTCore.Entities.Modem
{
    [BsonIgnoreExtraElements]
    public class ModemData
    {
        [BsonId]
        public string IMEI { get; set; } = string.Empty;
        public string FriendlyName { get; set; } = string.Empty;
        public string? AssignedPhoneNumberId { get; set; } = null;
        public bool IsEnabled { get; set; } = false;
        public bool IsReady { get; set; } = false;
        public bool IsConnected { get; set; } = false;
        public DateTime LastSeenReady { get; set; }
        public DateTime LastSeenConnected { get; set; }
        [BsonIgnoreIfDefault]
        public bool Is2GSwitchEnabled { get; set; } = false;
        [BsonIgnoreIfNull]
        public string? NetworkRestoreMode { get; set; } = null;
    }
}
