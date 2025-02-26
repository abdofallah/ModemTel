namespace IqraCore.Models.Api
{
    public class ApiKeyCreateModel
    {
        public string Name { get; set; } = string.Empty;
        public bool CanManagePhoneNumbers { get; set; } = false;
        public bool CanMakeCalls { get; set; } = true;
        public bool CanSendSms { get; set; } = true;
    }
}
