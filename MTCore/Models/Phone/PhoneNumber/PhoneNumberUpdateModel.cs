namespace MTCore.Models.Phone.PhoneNumber
{
    public class PhoneNumberUpdateModel
    {
        public string FriendlyName { get; set; } = string.Empty;
        public string? IncomingCallWebhookUrl { get; set; } = null;
        public string? IncomingSMSWebhookUrl { get; set; } = null;
        public bool IsActive { get; set; } = true;
        public string? CountryCode { get; set; } = null;
        public string? PhoneNumber { get; set; } = null;
        public bool? CanMakeCalls { get; set; } = null;
        public bool? CanSendSms { get; set; } = null;
        public bool? CanReceiveCalls { get; set; } = null;
        public bool? CanReceiveSms { get; set; } = null;
    }
}
