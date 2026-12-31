using MTCore.Models.Common;

namespace MTCore.Models.Phone.Message
{
    public class MessageHistoryRequestModel
    {
        public string? PhoneNumberId { get; set; }
        public string? ModemIMEI { get; set; }
        public string? Direction { get; set; }
        public string[]? Status { get; set; }
        public string? Search { get; set; }
        public string? From { get; set; }
        public string? To { get; set; }
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 25;
    }

    public class MessageHistoryItemModel
    {
        public string Id { get; set; } = string.Empty;
        public string PhoneNumberId { get; set; } = string.Empty;
        public string? PhoneNumberName { get; set; }
        public string ModemIMEI { get; set; } = string.Empty;
        public string? ModemName { get; set; }
        public string From { get; set; } = string.Empty;
        public string To { get; set; } = string.Empty;
        public string RemoteNumber { get; set; } = string.Empty;
        public string Body { get; set; } = string.Empty;
        public bool IsIncomplete { get; set; } = false;
        public int PartsReceived { get; set; } = 1;
        public int PartsExpected { get; set; } = 1;
        public bool HasUnreadableText { get; set; } = false;
        public string Direction { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public DateTime? SentAt { get; set; }
        public DateTime? DeliveredAt { get; set; }
        public string? ErrorMessage { get; set; }
    }

    public class MessageHistoryTotalsModel
    {
        public long Count { get; set; }
        public long Sent { get; set; }
        public long Received { get; set; }
        public long Failed { get; set; }
        public long NotConfirmed { get; set; }
    }

    public class MessageHistoryResultModel : PagedResultModel<MessageHistoryItemModel>
    {
        public MessageHistoryTotalsModel Totals { get; set; } = new MessageHistoryTotalsModel();
    }
}
