using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson;

namespace IqraCore.Entities.Api
{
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
        public bool CanMakeCalls { get; set; } = true;
        public bool CanSendSms { get; set; } = true;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime LastUsed { get; set; } = DateTime.UtcNow;
    }
}
