using MTCore.Models.Common;

namespace MTCore.Models.Phone.Call
{
    public class RecordingListRequestModel
    {
        public string? PhoneNumberId { get; set; }
        public string? ModemIMEI { get; set; }
        public string? CallId { get; set; }
        public string? Direction { get; set; }
        public string? Search { get; set; }
        public string? From { get; set; }
        public string? To { get; set; }
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 25;
    }

    public class CallRecordingModel
    {
        public string Id { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public bool IsComplete { get; set; }
        public bool IsFileMissing { get; set; }
        public int DurationSeconds { get; set; }
        public long SizeBytes { get; set; }
        public DateTime? DeletesAt { get; set; }
    }

    public class RecordingModel : CallRecordingModel
    {
        public string CallId { get; set; } = string.Empty;
        public string PhoneNumberId { get; set; } = string.Empty;
        public string? PhoneNumberName { get; set; }
        public string ModemIMEI { get; set; } = string.Empty;
        public string Direction { get; set; } = string.Empty;
        public string RemoteNumber { get; set; } = string.Empty;
        public string? Message { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime? EndedAt { get; set; }
        public int SampleRate { get; set; }
        public DateTime? DeletedAt { get; set; }
    }

    public class RecordingTotalsModel
    {
        public long Count { get; set; }
        public long DurationSeconds { get; set; }
        public long SizeBytes { get; set; }
    }

    public class RecordingListModel : PagedResultModel<RecordingModel>
    {
        public RecordingTotalsModel Totals { get; set; } = new RecordingTotalsModel();
    }

    public class RecordingUsageModel
    {
        public long Count { get; set; }
        public long SizeBytes { get; set; }
        public long? FreeBytes { get; set; }
        public bool IsDiskLow { get; set; }
    }
}
