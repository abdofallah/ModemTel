namespace IqraCore.Models.Phone.Call
{
    public class CallInitiateModel
    {
        public string PhoneNumberId { get; set; } = string.Empty;
        public string To { get; set; } = string.Empty;
        public string CallbackUrl { get; set; } = string.Empty;
    }
}
