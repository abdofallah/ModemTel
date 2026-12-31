using MTCore.Models.Common;
using MTCore.Models.Phone.Call;
using MTCore.Models.Phone.Message;

namespace MTCore.Models.App
{
    public class CurrentUserModel
    {
        public string Email { get; set; } = string.Empty;
        public string FirstName { get; set; } = string.Empty;
        public string LastName { get; set; } = string.Empty;
        public bool IsAdmin { get; set; }
        public string AppVersion { get; set; } = string.Empty;
    }

    public class AppSettingsModel
    {
        public int? ModemLogRetentionDays { get; set; }
        public int? RecordingRetentionDays { get; set; }
        public string? NotificationWebhookUrl { get; set; }
        public List<string>? NotificationEmails { get; set; }
        public bool IsEmailAvailable { get; set; }
    }

    public class NotificationTestModel
    {
        public string? Channel { get; set; }
    }

    public class OverviewWarningModel
    {
        public string Code { get; set; } = string.Empty;
        public string Severity { get; set; } = "warning";
        public string Message { get; set; } = string.Empty;
        public string? ModemIMEI { get; set; }
        public string? PhoneNumberId { get; set; }
        public string? NotificationId { get; set; }
    }

    public class OverviewModel
    {
        public List<CallHistoryItemModel> ActiveCalls { get; set; } = new List<CallHistoryItemModel>();
        public CallHistoryTotalsModel Calls { get; set; } = new CallHistoryTotalsModel();
        public MessageHistoryTotalsModel Messages { get; set; } = new MessageHistoryTotalsModel();
        public RecordingUsageModel Recordings { get; set; } = new RecordingUsageModel();
        public List<OverviewWarningModel> Warnings { get; set; } = new List<OverviewWarningModel>();
    }

    public class UpdateStatusModel
    {
        public bool IsEnabled { get; set; }
        public string CurrentVersion { get; set; } = string.Empty;
        public string? LatestVersion { get; set; }
        public bool IsUpdateAvailable { get; set; }
        public string? ReleaseName { get; set; }
        public string? ReleaseUrl { get; set; }
        public DateTime? PublishedAt { get; set; }
        public DateTime? LastCheckedAt { get; set; }
        public string? LastError { get; set; }
    }

    public class NotificationModel
    {
        public string Id { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string Severity { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string? PhoneNumberId { get; set; }
        public string? Link { get; set; }
        public bool IsRead { get; set; }
        public DateTime CreatedAt { get; set; }
        public string WebhookStatus { get; set; } = "none";
        public string EmailStatus { get; set; } = "none";
    }

    public class NotificationListModel : PagedResultModel<NotificationModel>
    {
        public long UnreadCount { get; set; }
    }
}
