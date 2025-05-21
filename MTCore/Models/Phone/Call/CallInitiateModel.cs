namespace MTCore.Models.Phone.Call
{
    public class CallInitiateModel
    {
        public string PhoneNumberId { get; set; } = string.Empty;
        public string To { get; set; } = string.Empty;
        public string StatusCallback { get; set; } = string.Empty;
        public string StreamUrl { get; set; } = string.Empty;
        public string StreamToken { get; set; } = string.Empty;
    }
}
