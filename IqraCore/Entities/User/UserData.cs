using MongoDB.Bson.Serialization.Attributes;

namespace IqraCore.Entities.User
{
    public class UserData
    {
        [BsonId]
        public string Email { get; set; } = string.Empty;
        public string FirstName { get; set; } = string.Empty;
        public string LastName { get; set; } = string.Empty;

        public string PasswordSHA { get; set; } = string.Empty;

        public UserPermission Permissions { get; set; } = new UserPermission();
    }
}
