namespace IqraCore.Models.Phone.PhoneNumber
{
    public class PhoneNumberCreateModel
    {
        public string FriendlyName { get; set; } = string.Empty;
        public string CountryCode { get; set; } = string.Empty;
        public string PhoneNumber { get; set; } = string.Empty;
        public string WebhookUrl { get; set; } = string.Empty;
    }
}
