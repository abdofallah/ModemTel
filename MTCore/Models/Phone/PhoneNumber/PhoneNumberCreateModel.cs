namespace MTCore.Models.Phone.PhoneNumber
{
    public class PhoneNumberCreateModel
    {
        public string FriendlyName { get; set; } = string.Empty;
        public string CountryCode { get; set; } = string.Empty;
        public string PhoneNumber { get; set; } = string.Empty;
        public string? WebhookUrl { get; set; } = null;
        public string? IncomingCallWebhookUrl { get; set; } = null;
        public string? IncomingSMSWebhookUrl { get; set; } = null;
        public bool IsActive { get; set; } = true;
    }
}
