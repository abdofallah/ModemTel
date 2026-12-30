namespace MTCore.Models.Phone.Message
{
    public class MessageSendModel
    {
        public string PhoneNumberId { get; set; } = string.Empty;
        public string To { get; set; } = string.Empty;
        public string Body { get; set; } = string.Empty;
        public string? StatusCallback { get; set; } = null;
    }
}
