using Microsoft.Extensions.Logging;
using MTCore.Entities.App;
using MTCore.Entities.Helpers;
using MTCore.Entities.Phone.Call;
using MTCore.Entities.Phone.Message;
using MTCore.Entities.Phone.Plan;
using MTCore.Entities.PhoneNumber;
using MTCore.Entities.Webhook;
using MTInfrastructure.Helpers;
using MTInfrastructure.Plans;
using MTInfrastructure.Repositories.Webhook;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MTInfrastructure.Managers.Webhook
{
    public record WebhookPost(WebhookAnswer Answer, string? Text, bool IsUnreachable);

    public class WebhookSources
    {
        public required Func<string, Task<PhoneNumberData?>> GetNumber { get; init; }
        public required Func<string, Task<PlanData?>> GetPlan { get; init; }
        public required Func<Task<AppSettingsData>> GetSettings { get; init; }
        public required Func<string, Task<MessageData?>> GetMessage { get; init; }
        public required Func<string, string, Task> AddCallLog { get; init; }
        public required Func<string, string, Task> SetNotificationStatus { get; init; }
    }

    public class WebhookManager
    {
        private readonly ILogger _logger;
        private readonly IHttpClientFactory _httpClientFactory;
        private const int MaxErrorText = 200;
        private WebhookSources _sources = null!;

        public WebhookManager(ILogger logger, IHttpClientFactory httpClientFactory)
        {
            _logger = logger;
            _httpClientFactory = httpClientFactory;
        }

        public WebhookOutbox Outbox { get; private set; } = null!;

        public void SetDependencies(IWebhookEventStore store, WebhookSources sources)
        {
            _sources = sources;
            Outbox = new WebhookOutbox(store, _logger)
            {
                Send = async (url, body) => (await Post(url, body, false)).Answer,
                GetAddress = GetAddress,
                GetBody = GetBody,
                OnResult = HandleResult
            };
        }

        public Task<FunctionReturnResult<string?>> SendSimpleCallIncomingEvent(CallSessionData callSession, Func<Task<bool>> isRinging)
        {
            return RequestInstructions(callSession, "incoming", body => new IncomingCallRequest
            {
                Send = limit => Post(callSession.StatusCallbackUrl, body, true, limit),
                IsRinging = isRinging
            }.Run());
        }

        public Task<FunctionReturnResult<string?>> RequestCallInstructions(CallSessionData callSession, string? url, string callStatus)
        {
            return RequestInstructions(callSession, callStatus, body => Post(url, body, true));
        }

        private static async Task<FunctionReturnResult<string?>> RequestInstructions(CallSessionData callSession, string callStatus, Func<string, Task<WebhookPost>> send)
        {
            var payload = CreateCallPayload(callSession, callStatus);
            payload.AudioSampleRate = callSession.AudioSampleRate;
            payload.Direction = "inbound";

            var post = await send(JsonSerializer.Serialize(payload));
            if (post.Answer.Result == WebhookResultEnum.Delivered) return new FunctionReturnResult<string?> { Success = true, Data = post.Text };
            return new FunctionReturnResult<string?> { Code = $"SendSimpleCallIncomingEvent:SendWebhookEvent:{post.Answer.Code}", Message = CleanErrorText(post.Text) };
        }

        public static string CleanErrorText(string? text)
        {
            var cleaned = new StringBuilder();
            foreach (var rune in (text ?? string.Empty).EnumerateRunes())
            {
                bool isSpace = Rune.IsWhiteSpace(rune) || Rune.IsControl(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format;
                if (isSpace && (cleaned.Length == 0 || cleaned[^1] == ' ')) continue;
                if (cleaned.Length + rune.Utf16SequenceLength > MaxErrorText) break;
                cleaned.Append(isSpace ? " " : rune.ToString());
            }
            return cleaned.ToString().TrimEnd();
        }

        public Task SendCallAnsweredEvent(CallSessionData callSession)
        {
            var payload = CreateCallPayload(callSession, "in-progress");
            payload.AudioSampleRate = callSession.AudioSampleRate;
            return AddCallEvent(callSession, payload);
        }

        public Task SendCallEndedEvent(CallSessionData callSession)
        {
            var payload = CreateCallPayload(callSession, "completed");
            payload.Duration = callSession.DurationSeconds;
            payload.ErrorCode = callSession.PlanCode;
            payload.ErrorInfo = callSession.PlanCode == null ? null : PlanView.GetRefusal(callSession.PlanCode);
            return AddCallEvent(callSession, payload);
        }

        public Task SendCallFailedEvent(CallSessionData callSession, string code, string reason)
        {
            var payload = CreateCallPayload(callSession, "failed");
            payload.Duration = callSession.DurationSeconds;
            payload.ErrorCode = code;
            payload.ErrorInfo = reason;
            return AddCallEvent(callSession, payload);
        }

        public Task SendCallMissedEvent(CallSessionData callSession) => AddCallEvent(callSession, CreateCallPayload(callSession, "no-answer"));

        public Task SendCallBusyEvent(CallSessionData callSession) => AddCallEvent(callSession, CreateCallPayload(callSession, "busy"));

        private static WebhookStatusPayload CreateCallPayload(CallSessionData callSession, string callStatus)
        {
            return new WebhookStatusPayload
            {
                CallId = callSession.Id,
                CallStatus = callStatus,
                From = callSession.From,
                To = callSession.To,
                Direction = callSession.Direction == CallDirectionEnum.Inbound ? "inbound" : "outbound",
                Timestamp = DateTime.UtcNow
            };
        }

        private Task AddCallEvent(CallSessionData callSession, WebhookStatusPayload payload)
        {
            if (string.IsNullOrWhiteSpace(callSession.StatusCallbackUrl)) return Task.CompletedTask;
            return Outbox.Add(new WebhookEventData
            {
                Kind = WebhookEventKindEnum.Call,
                SubjectId = callSession.Id,
                Status = payload.CallStatus,
                PhoneNumberId = callSession.PhoneNumberId,
                Url = callSession.StatusCallbackUrl,
                Json = JsonSerializer.Serialize(payload)
            });
        }

        public Task<bool> SendMessageReceivedEvent(string? webhookUrl, MessageData message, Func<Task<bool>> saveMessage)
        {
            if (string.IsNullOrWhiteSpace(webhookUrl)) return saveMessage();
            return Outbox.Add(new WebhookEventData { Kind = WebhookEventKindEnum.MessageReceived, SubjectId = message.Id, Status = "received", PhoneNumberId = message.PhoneNumberId }, saveMessage);
        }

        public Task SendMessageSentEvent(MessageData message) => AddMessageStatus(message, "sent");

        public Task SendMessageFailedEvent(MessageData message) => AddMessageStatus(message, "failed");

        public Task SendMessageNotConfirmedEvent(MessageData message) => AddMessageStatus(message, "not-confirmed");

        private Task AddMessageStatus(MessageData message, string status)
        {
            if (string.IsNullOrWhiteSpace(message.StatusCallbackUrl)) return Task.CompletedTask;
            return Outbox.Add(new WebhookEventData { Kind = WebhookEventKindEnum.MessageStatus, SubjectId = message.Id, Status = status, PhoneNumberId = message.PhoneNumberId, Url = message.StatusCallbackUrl });
        }

        public Task AddNotification(string notificationId, PlanWebhookPayload payload, bool isPlan)
        {
            return Outbox.Add(new WebhookEventData
            {
                Kind = isPlan ? WebhookEventKindEnum.Plan : WebhookEventKindEnum.Notification,
                SubjectId = notificationId,
                Status = payload.Event,
                PhoneNumberId = payload.PhoneNumberId,
                Json = JsonSerializer.Serialize(payload)
            });
        }

        public async Task<bool> SendTestNotification(string webhookUrl, PlanWebhookPayload payload)
        {
            var post = await Post(webhookUrl, JsonSerializer.Serialize(payload), false);
            if (post.Answer.Result != WebhookResultEnum.Delivered) _logger.LogWarning($"The test webhook failed ({post.Answer.Code}).");
            return post.Answer.Result == WebhookResultEnum.Delivered;
        }

        private async Task<string?> GetAddress(WebhookEventData webhookEvent)
        {
            switch (webhookEvent.Kind)
            {
                case WebhookEventKindEnum.MessageReceived:
                    return (await _sources.GetNumber(webhookEvent.PhoneNumberId!))?.IncomingSMSEventWebhookUrl;
                case WebhookEventKindEnum.Plan:
                    var plan = await _sources.GetPlan(webhookEvent.PhoneNumberId!);
                    if (plan == null) return null;
                    return string.IsNullOrWhiteSpace(plan.Config.WebhookUrl) ? (await _sources.GetSettings()).NotificationWebhookUrl : plan.Config.WebhookUrl;
                case WebhookEventKindEnum.Notification:
                    return (await _sources.GetSettings()).NotificationWebhookUrl;
                default:
                    return webhookEvent.Url;
            }
        }

        private async Task<string?> GetBody(WebhookEventData webhookEvent)
        {
            if (webhookEvent.Json != null) return webhookEvent.Json;

            var message = await _sources.GetMessage(webhookEvent.SubjectId);
            if (message == null) return null;
            return JsonSerializer.Serialize(new MessageWebhookPayload
            {
                MessageId = message.Id,
                PhoneNumberId = message.PhoneNumberId,
                From = message.From,
                To = message.To,
                Body = message.Body,
                IsIncomplete = message.IsIncomplete,
                PartsReceived = message.PartsReceived,
                PartsExpected = message.PartsExpected,
                HasUnreadableText = message.HasUnreadableText,
                MessageStatus = webhookEvent.Status,
                Direction = message.Direction == MessageDirectionEnum.Inbound ? "inbound" : "outbound",
                Timestamp = webhookEvent.CreatedAt,
                ErrorInfo = string.IsNullOrEmpty(message.ErrorMessage) ? null : message.ErrorMessage
            });
        }

        private async Task HandleResult(WebhookEventData webhookEvent, WebhookAnswer answer, bool isFinished)
        {
            bool isDelivered = answer.Result == WebhookResultEnum.Delivered;
            if (webhookEvent.Kind is WebhookEventKindEnum.Plan or WebhookEventKindEnum.Notification)
            {
                if (isDelivered || webhookEvent.Tries == 1) await _sources.SetNotificationStatus(webhookEvent.SubjectId, isDelivered ? "sent" : "failed");
            }
            else if (webhookEvent.Kind == WebhookEventKindEnum.Call && isFinished && !isDelivered)
            {
                await _sources.AddCallLog(webhookEvent.SubjectId, $"The webhook \"{webhookEvent.Status}\" was not delivered ({answer.Code})");
            }
        }

        private async Task<WebhookPost> Post(string? url, string body, bool isAnswerNeeded, TimeSpan? limit = null)
        {
            if (!HttpUrl.IsValid(url)) return new WebhookPost(new WebhookAnswer(WebhookResultEnum.Refused, "INVALID_URL"), "The webhook URL must be an absolute http or https URL", false);

            using var timeout = new CancellationTokenSource(limit ?? Timeout.InfiniteTimeSpan);
            try
            {
                using var httpClient = _httpClientFactory.CreateClient("WebhookClient");
                using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                using var response = await httpClient.SendAsync(request, isAnswerNeeded ? HttpCompletionOption.ResponseContentRead : HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                string? text = isAnswerNeeded ? await response.Content.ReadAsStringAsync(timeout.Token) : null;

                int code = (int)response.StatusCode;
                var result = response.IsSuccessStatusCode ? WebhookResultEnum.Delivered : code is 408 or 429 or >= 500 ? WebhookResultEnum.TryAgain : WebhookResultEnum.Refused;
                return new WebhookPost(new WebhookAnswer(result, $"STATUS_CODE_{code}"), text, false);
            }
            catch (OperationCanceledException)
            {
                return new WebhookPost(new WebhookAnswer(WebhookResultEnum.TryAgain, "TIMEOUT"), "The app did not answer in time", false);
            }
            catch (HttpRequestException ex)
            {
                bool isUnreachable = ex.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError;
                return new WebhookPost(new WebhookAnswer(WebhookResultEnum.TryAgain, isUnreachable ? "NO_CONNECTION" : "EXCEPTION"), isUnreachable ? "The app could not be reached" : "The connection to the app failed", isUnreachable);
            }
            catch (Exception ex)
            {
                return new WebhookPost(new WebhookAnswer(WebhookResultEnum.TryAgain, "EXCEPTION"), ex.GetType().Name, false);
            }
        }
    }
}
