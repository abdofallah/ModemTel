using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson;

namespace MTCore.Entities.Api
{
    [BsonIgnoreExtraElements]
    public class ApiKeyData
    {
        [BsonId]
        [BsonRepresentation(BsonType.ObjectId)]
        public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

        public string UserId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string KeyValue { get; set; } = string.Empty;
        public bool IsActive { get; set; } = true;

        // Permissions
        public bool CanManagePhoneNumbers { get; set; } = false;
        public bool CanMakeCalls { get; set; } = false;
        public bool CanSendSms { get; set; } = false;
        public bool CanManageRecordings { get; set; } = false;

        public ApiNumberAccessEnum NumberAccess { get; set; } = ApiNumberAccessEnum.All;
        public List<string> PhoneNumberIds { get; set; } = new List<string>();

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? LastUsed { get; set; } = null;
    }
}
