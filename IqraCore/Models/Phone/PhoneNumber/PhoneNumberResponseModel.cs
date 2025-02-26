namespace IqraCore.Models.Phone.PhoneNumber
{
    public class PhoneNumberResponseModel
    {
        public string Id { get; set; } = string.Empty;
        public string CountryCode { get; set; } = string.Empty;
        public string Number { get; set; } = string.Empty;
        public string FriendlyName { get; set; } = string.Empty;
        public string ModemIMEI { get; set; } = string.Empty;
        public bool IsActive { get; set; }
        public string WebhookUrl { get; set; } = string.Empty;
        public bool CanMakeCalls { get; set; }
        public bool CanSendSms { get; set; }
        public bool CanReceiveCalls { get; set; }
        public bool CanReceiveSms { get; set; }
        public bool IsInUse { get; set; }
        public string CreatedAt { get; set; } = string.Empty;
    }
}
