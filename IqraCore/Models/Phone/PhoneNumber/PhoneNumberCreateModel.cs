namespace IqraCore.Models.Phone.PhoneNumber
{
    public class PhoneNumberCreateModel
    {
        public string FriendlyName { get; set; } = string.Empty;
        public string ModemIMEI { get; set; } = string.Empty;
        public string WebhookUrl { get; set; } = string.Empty;
    }
}
