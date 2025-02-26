namespace IqraCore.Models.Phone.PhoneNumber
{
    public class PhoneNumberUpdateModel
    {
        public string FriendlyName { get; set; } = string.Empty;
        public string WebhookUrl { get; set; } = string.Empty;
        public bool IsActive { get; set; } = true;
    }
}
