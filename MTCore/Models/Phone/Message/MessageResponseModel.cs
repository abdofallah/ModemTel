using System.Text.Json.Serialization;

namespace MTCore.Models.Phone.Message
{
    public class MessageResponseModel
    {
        public string Id { get; set; } = string.Empty;
        public string PhoneNumberId { get; set; } = string.Empty;
        public string From { get; set; } = string.Empty;
        public string To { get; set; } = string.Empty;
        public string Body { get; set; } = string.Empty;
        public bool IsIncomplete { get; set; } = false;
        public int PartsReceived { get; set; } = 1;
        public int PartsExpected { get; set; } = 1;
        public bool HasUnreadableText { get; set; } = false;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Parts { get; set; } = null;
        public string Direction { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string CreatedAt { get; set; } = string.Empty;
        public string SentAt { get; set; } = string.Empty;
        public string DeliveredAt { get; set; } = string.Empty;
    }
}
