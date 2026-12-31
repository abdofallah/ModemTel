using MTInfrastructure.Managers.Audio;
using Microsoft.Extensions.Logging;
using MTCore.Entities.Helpers;
using MTCore.Entities.Notification;
using MTCore.Entities.Phone.Plan;
using MTCore.Entities.PhoneNumber;
using MTCore.Entities.Webhook;
using MTCore.Models.App;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Live;
using MTInfrastructure.Managers.Phone;
using MTInfrastructure.Plans;
using MTInfrastructure.Managers.Webhook;
using MTInfrastructure.Repositories.App;

namespace MTInfrastructure.Managers.App
{
    public class NotificationManager : IPlanNotifier
    {
        private readonly NotificationRepository _notificationRepository;
        private readonly AppSettingsManager _appSettingsManager;
        private readonly WebhookManager _webhookManager;
        private readonly SmtpEmailService _emailService;
        private readonly LiveEventsManager _liveEventsManager;
        private readonly ILogger<NotificationManager> _logger;

        public NotificationManager(
            NotificationRepository notificationRepository,
            AppSettingsManager appSettingsManager,
            WebhookManager webhookManager,
            SmtpEmailService emailService,
            LiveEventsManager liveEventsManager,
            ILogger<NotificationManager> logger)
        {
            _notificationRepository = notificationRepository;
            _appSettingsManager = appSettingsManager;
            _webhookManager = webhookManager;
            _emailService = emailService;
            _liveEventsManager = liveEventsManager;
            _logger = logger;
        }

        public async Task<FunctionReturnResult<NotificationListModel>> GetNotifications(bool unreadOnly, int page, int pageSize)
        {
            var result = new FunctionReturnResult<NotificationListModel>();
            if (!HistoryFilters.IsValidPaging(page, pageSize))
            {
                result.Code = "GetNotifications:INVALID_PAGING";
                result.Message = HistoryFilters.InvalidPagingMessage;
                return result;
            }

            try
            {
                var (items, total) = await _notificationRepository.GetNotifications(unreadOnly, page, pageSize);
                result.Success = true;
                result.Data = new NotificationListModel
                {
                    Items = items.Select(MapToModel).ToList(),
                    Total = total,
                    Page = page,
                    PageSize = pageSize,
                    UnreadCount = await _notificationRepository.GetUnreadCount()
                };
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading notifications");
                result.Code = "GetNotifications:FAILED";
                result.Message = "Could not read the notifications";
                return result;
            }
        }

        public async Task<FunctionReturnResult> MarkRead(string id)
        {
            var result = new FunctionReturnResult();
            if (!await _notificationRepository.MarkRead(id))
            {
                result.Code = "MarkNotificationRead:NOT_FOUND";
                result.Message = "Notification not found";
                return result;
            }

            result.Success = true;
            return result;
        }

        public async Task<FunctionReturnResult> MarkAllRead()
        {
            await _notificationRepository.MarkAllRead();
            return new FunctionReturnResult { Success = true };
        }

        public async Task NotifyUpdateAvailable(string version, string releaseUrl)
        {
            const string type = "update.available";
            if (await _notificationRepository.ExistsWithLink(type, releaseUrl)) return;

            await AddNotification(new NotificationData
            {
                Type = type,
                Severity = "info",
                Title = "Update available",
                Message = $"ModemTel {version} has been released.",
                Link = releaseUrl
            });
        }

        public Task NotifyDefaultVoice(string message)
        {
            return AddNotification(new NotificationData { Type = DefaultVoiceChange.NoticeType, Severity = "warning", Title = "New default voice", Message = message });
        }

        public async Task<List<OverviewWarningModel>> GetOpenNotices()
        {
            var notice = await _notificationRepository.GetUnread(DefaultVoiceChange.NoticeType);
            if (notice == null) return new List<OverviewWarningModel>();
            return new List<OverviewWarningModel> { new OverviewWarningModel { Code = notice.Type, Severity = notice.Severity, Message = notice.Message, NotificationId = notice.Id } };
        }

        public async Task NotifyNetworkMode(string modemName)
        {
            await AddNotification(new NotificationData
            {
                Type = "modem.network_mode",
                Severity = "warning",
                Title = "Modem may still be on 2G",
                Message = $"{modemName} could not be switched back after a balance check. ModemTel keeps trying."
            });
        }

        public async Task NotifyRecording(string type, string title, string message, PhoneNumberData? number)
        {
            var notification = new NotificationData
            {
                Type = type,
                Severity = "warning",
                Title = title,
                Message = message,
                PhoneNumberId = number?.Id
            };
            await AddNotification(notification);

            var payload = new PlanWebhookPayload
            {
                Event = type,
                PhoneNumberId = number?.Id ?? string.Empty,
                PhoneNumberName = number?.FriendlyName ?? string.Empty,
                Message = message
            };
            var settings = await _appSettingsManager.GetSettingsData();
            Deliver(notification, payload, settings.NotificationWebhookUrl, settings.NotificationEmails).FireAndForget(_logger);
        }

        public async Task NotifyPlan(PlanNumber number, PlanData plan, PlanEvent planEvent)
        {
            var notification = new NotificationData
            {
                Type = planEvent.Type,
                Severity = planEvent.Severity,
                Title = planEvent.Title,
                Message = $"{number.Name}: {planEvent.Message}",
                PhoneNumberId = number.Id
            };
            await AddNotification(notification);

            var payload = new PlanWebhookPayload
            {
                Event = planEvent.Type,
                PhoneNumberId = number.Id,
                PhoneNumberName = number.Name,
                PlanName = plan.Config.Name,
                Message = planEvent.Message,
                Code = planEvent.Code,
                BundleId = planEvent.BundleId,
                BundleName = planEvent.BundleName,
                Remaining = planEvent.Remaining,
                Unit = planEvent.Unit,
                IsLocalOnly = planEvent.IsLocalOnly,
                Credit = plan.State.Credit,
                CycleStart = plan.State.CycleStart,
                CycleEnd = plan.State.CycleEnd
            };

            var settings = await _appSettingsManager.GetSettingsData();
            string? targetUrl = string.IsNullOrWhiteSpace(plan.Config.WebhookUrl) ? settings.NotificationWebhookUrl : plan.Config.WebhookUrl;
            List<string> recipients = plan.Config.NotifyEmails.Count > 0 ? plan.Config.NotifyEmails : settings.NotificationEmails;

            Deliver(notification, payload, targetUrl, recipients).FireAndForget(_logger);
        }

        public async Task<FunctionReturnResult> SendTest(string? channel)
        {
            var result = new FunctionReturnResult();
            if (channel != "webhook" && channel != "email")
            {
                result.Code = "TestNotification:INVALID_CHANNEL";
                result.Message = "Choose webhook or email";
                return result;
            }

            var settings = await _appSettingsManager.GetSettingsData();
            bool isConfigured = channel == "webhook"
                ? !string.IsNullOrWhiteSpace(settings.NotificationWebhookUrl)
                : _emailService.IsAvailable && settings.NotificationEmails.Count > 0;
            if (!isConfigured)
            {
                result.Code = "TestNotification:NOT_CONFIGURED";
                result.Message = channel == "webhook" ? "Save a webhook URL first" : "Email needs the SMTP settings and a saved recipient";
                return result;
            }

            bool sent = channel == "webhook"
                ? await _webhookManager.SendPlanEvent(settings.NotificationWebhookUrl!, new PlanWebhookPayload { Event = "test", Message = "Test notification" })
                : await _emailService.SendAsync(settings.NotificationEmails, "ModemTel test notification", "Email notifications from ModemTel are working.");
            if (!sent)
            {
                result.Code = "TestNotification:FAILED";
                result.Message = "The test could not be delivered. Check the settings and the server log";
                return result;
            }

            result.Success = true;
            return result;
        }

        private async Task AddNotification(NotificationData notification)
        {
            await _notificationRepository.InsertNotification(notification);
            _liveEventsManager.Publish("notification.created", MapToModel(notification));
        }

        private async Task Deliver(NotificationData notification, PlanWebhookPayload payload, string? webhookUrl, List<string> recipients)
        {
            string webhookStatus = "none";
            if (!string.IsNullOrWhiteSpace(webhookUrl))
            {
                webhookStatus = await _webhookManager.SendPlanEvent(webhookUrl, payload) ? "sent" : "failed";
            }

            string emailStatus = "none";
            if (recipients.Count > 0 && _emailService.IsAvailable)
            {
                emailStatus = await _emailService.SendAsync(recipients, $"ModemTel: {notification.Title}", notification.Message) ? "sent" : "failed";
            }

            if (webhookStatus != "none" || emailStatus != "none")
            {
                await _notificationRepository.SetDeliveryStatus(notification.Id, webhookStatus, emailStatus);
            }
        }

        private static NotificationModel MapToModel(NotificationData notification)
        {
            return new NotificationModel
            {
                Id = notification.Id,
                Type = notification.Type,
                Severity = notification.Severity,
                Title = notification.Title,
                Message = notification.Message,
                PhoneNumberId = notification.PhoneNumberId,
                Link = notification.Link,
                IsRead = notification.IsRead,
                CreatedAt = notification.CreatedAt,
                WebhookStatus = notification.WebhookStatus,
                EmailStatus = notification.EmailStatus
            };
        }
    }
}
