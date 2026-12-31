namespace MTCore.Models.Api
{
    public class ApiKeyResponseModel
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Key { get; set; } = string.Empty;
        public bool IsActive { get; set; }
        public bool CanManagePhoneNumbers { get; set; }
        public bool CanMakeCalls { get; set; }
        public bool CanSendSms { get; set; }
        public bool CanManageRecordings { get; set; }
        public string NumberAccess { get; set; } = string.Empty;
        public List<string> PhoneNumberIds { get; set; } = new List<string>();
        public string CreatedAt { get; set; } = string.Empty;
        public string? LastUsed { get; set; } = null;
    }
}
