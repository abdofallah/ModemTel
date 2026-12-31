using MTCore.Models.Common;

namespace MTCore.Models.Phone.Call
{
    public class CallHistoryRequestModel
    {
        public string? PhoneNumberId { get; set; }
        public string? ModemIMEI { get; set; }
        public string? Direction { get; set; }
        public string[]? Status { get; set; }
        public bool? Answered { get; set; }
        public string? Search { get; set; }
        public string? From { get; set; }
        public string? To { get; set; }
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 25;
    }

    public class CallHistoryItemModel
    {
        public string? Id { get; set; }
        public string? PhoneNumberId { get; set; }
        public string? PhoneNumberName { get; set; }
        public string ModemIMEI { get; set; } = string.Empty;
        public string? ModemName { get; set; }
        public string From { get; set; } = string.Empty;
        public string To { get; set; } = string.Empty;
        public string RemoteNumber { get; set; } = string.Empty;
        public string Direction { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public bool IsActive { get; set; }
        public bool IsAnswered { get; set; }
        public DateTime StartTime { get; set; }
        public DateTime? AnsweredTime { get; set; }
        public DateTime? EndTime { get; set; }
        public int? DurationSeconds { get; set; }
        public string? PlanCode { get; set; }
        public CallRecordingModel? Recording { get; set; }
        public int AudioSampleRate { get; set; }
        public string ListenState { get; set; } = string.Empty;
    }

    public class CurrentCallModel
    {
        public string? CallId { get; set; }
        public string? PhoneNumberId { get; set; }
        public string Direction { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string From { get; set; } = string.Empty;
        public string To { get; set; } = string.Empty;
        public string RemoteNumber { get; set; } = string.Empty;
        public DateTime StartTime { get; set; }
        public DateTime? AnsweredTime { get; set; }
        public int AudioSampleRate { get; set; }
        public string ListenState { get; set; } = string.Empty;
    }

    public class CallDetailsModel : CallHistoryItemModel
    {
        public List<string> Logs { get; set; } = new List<string>();
    }

    public class CallHistoryTotalsModel
    {
        public long Count { get; set; }
        public long Inbound { get; set; }
        public long Outbound { get; set; }
        public long Answered { get; set; }
        public long Missed { get; set; }
        public long Failed { get; set; }
        public long DurationSeconds { get; set; }
        public double Minutes => Math.Round(DurationSeconds / 60.0, 1);
    }

    public class CallHistoryResultModel : PagedResultModel<CallHistoryItemModel>
    {
        public CallHistoryTotalsModel Totals { get; set; } = new CallHistoryTotalsModel();
    }
}
