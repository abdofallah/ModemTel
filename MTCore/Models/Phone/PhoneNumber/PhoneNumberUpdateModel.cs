namespace MTCore.Models.Phone.PhoneNumber
{
    public class PhoneNumberUpdateModel
    {
        public string FriendlyName { get; set; } = string.Empty;
        public string IncomingCallWebhookUrl { get; set; } = string.Empty;
        public string IncomingSMSWebhookUrl { get; set; } = string.Empty;
        public bool IsActive { get; set; } = true;
    }
}
