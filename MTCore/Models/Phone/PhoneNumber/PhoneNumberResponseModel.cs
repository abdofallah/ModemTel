using MTCore.Entities.PhoneNumber;

namespace MTCore.Models.Phone.PhoneNumber
{
    public class PhoneNumberResponseModel
    {
        public string Id { get; set; } = string.Empty;
        public string CountryCode { get; set; } = string.Empty;
        public string Number { get; set; } = string.Empty;
        public string FriendlyName { get; set; } = string.Empty;
        public string? ModemIMEI { get; set; } = null;
        public bool IsActive { get; set; }
        public string IncomingCallEventWebhookUrl { get; set; } = string.Empty;
        public string IncomingSMSEventWebhookUrl { get; set; } = string.Empty;
        public bool CanMakeCalls { get; set; }
        public bool CanSendSms { get; set; }
        public bool CanReceiveCalls { get; set; }
        public bool CanReceiveSms { get; set; }
        public bool IsInUse { get; set; }
        public PhoneNumberRecordingData Recording { get; set; } = new PhoneNumberRecordingData();
        public string CreatedAt { get; set; } = string.Empty;
    }
}
