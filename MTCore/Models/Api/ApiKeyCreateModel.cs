using MTCore.Entities.Api;

namespace MTCore.Models.Api
{
    public class ApiKeyCreateModel
    {
        public string Name { get; set; } = string.Empty;
        public bool CanManagePhoneNumbers { get; set; } = false;
        public bool CanMakeCalls { get; set; } = true;
        public bool CanSendSms { get; set; } = true;
        public bool CanManageRecordings { get; set; } = false;
        public ApiNumberAccessEnum? NumberAccess { get; set; } = null;
        public List<string>? PhoneNumberIds { get; set; } = null;
    }
}
