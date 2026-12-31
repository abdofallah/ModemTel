using MTCore.Entities.Webhook;
using Microsoft.Extensions.Logging;
using System.Text;
using System.Text.Json;
using MTCore.Entities.Helpers;
using MTInfrastructure.Helpers;
using MTInfrastructure.Plans;
using MTCore.Entities.Phone.Call;
using MTCore.Entities.Phone.Message;

namespace MTInfrastructure.Managers.Webhook
{
    public class WebhookManager
    {
        private readonly ILogger<WebhookManager> _logger;

        private readonly IHttpClientFactory _httpClientFactory;

        public WebhookManager(
            ILogger<WebhookManager> logger,
            IHttpClientFactory httpClientFactory
        )
        {
            _logger = logger;
            _httpClientFactory = httpClientFactory;
        }

        /**
         * 
         *
         * CALLING
         * 
         * 
        **/

        public Task<FunctionReturnResult<string?>> SendSimpleCallIncomingEvent(CallSessionData callSession)
        {
            return RequestCallInstructions(callSession, callSession.StatusCallbackUrl, "incoming");
        }

        public async Task<FunctionReturnResult<string?>> RequestCallInstructions(CallSessionData callSession, string? url, string callStatus)
        {
            var result = new FunctionReturnResult<string?>();

            var webhooksatus = new WebhookStatusPayload()
            {
                CallId = callSession.Id,
                CallStatus = callStatus,
                AudioSampleRate = callSession.AudioSampleRate,
                From = callSession.From,
                To = callSession.To,
                Direction = "inbound",
                Timestamp = DateTime.UtcNow
            };

            var responseResult = await SendWebhookEvent(url, webhooksatus);
            if (!responseResult.Success)
            {
                result.Code = "SendSimpleCallIncomingEvent:" + responseResult.Code;
                result.Message = responseResult.Message;
                return result;
            }

            result.Success = true;
            result.Data = responseResult.Data;
            return result;
        }

        public async Task SendCallAnsweredEvent(CallSessionData callSession)
        {
            var webhooksatus = new WebhookStatusPayload()
            {
                CallId = callSession.Id,
                CallStatus = "in-progress",
                AudioSampleRate = callSession.AudioSampleRate,
                From = callSession.From,
                To = callSession.To,
                Direction = callSession.Direction == CallDirectionEnum.Inbound ? "inbound" : "outbound",
                Timestamp = DateTime.UtcNow
            };

            await SendWebhookEvent(callSession.StatusCallbackUrl, webhooksatus);
        }

        public async Task SendCallEndedEvent(CallSessionData callSession)
        {
            var webhooksatus = new WebhookStatusPayload()
            {
                CallId = callSession.Id,
                CallStatus = "completed",
                From = callSession.From,
                To = callSession.To,
                Direction = callSession.Direction == CallDirectionEnum.Inbound ? "inbound" : "outbound",
                Timestamp = DateTime.UtcNow,
                Duration = callSession.DurationSeconds,
                ErrorCode = callSession.PlanCode,
                ErrorInfo = callSession.PlanCode == null ? null : PlanView.GetRefusal(callSession.PlanCode)
            };

            await SendWebhookEvent(callSession.StatusCallbackUrl, webhooksatus);
        }

        public async Task SendCallFailedEvent(CallSessionData callSession, string code, string reason)
        {
            var webhooksatus = new WebhookStatusPayload()
            {
                CallId = callSession.Id,
                CallStatus = "failed",
                From = callSession.From,
                To = callSession.To,
                Direction = callSession.Direction == CallDirectionEnum.Inbound ? "inbound" : "outbound",
                Timestamp = DateTime.UtcNow,
                Duration = callSession.DurationSeconds,
                ErrorCode = code,
                ErrorInfo = reason
            };

            await SendWebhookEvent(callSession.StatusCallbackUrl, webhooksatus);
        }

        public async Task SendCallMissedEvent(CallSessionData callSession)
        {
            var webhooksatus = new WebhookStatusPayload()
            {
                CallId = callSession.Id,
                CallStatus = "no-answer",
                From = callSession.From,
                To = callSession.To,
                Direction = callSession.Direction == CallDirectionEnum.Inbound ? "inbound" : "outbound",
                Timestamp = DateTime.UtcNow
            };

            await SendWebhookEvent(callSession.StatusCallbackUrl, webhooksatus);
        }

        public async Task SendCallBusyEvent(CallSessionData callSession)
        {
            var webhooksatus = new WebhookStatusPayload()
            {
                CallId = callSession.Id,
                CallStatus = "busy",
                From = callSession.From,
                To = callSession.To,
                Direction = callSession.Direction == CallDirectionEnum.Inbound ? "inbound" : "outbound",
                Timestamp = DateTime.UtcNow
            };

            await SendWebhookEvent(callSession.StatusCallbackUrl, webhooksatus);
        }

        private async Task<FunctionReturnResult<string?>> SendWebhookEvent<TPayload>(string? webhookUrl, TPayload payload)
        {
            var result = new FunctionReturnResult<string?>();

            if (!HttpUrl.IsValid(webhookUrl))
            {
                result.Code = "SendWebhookEvent:INVALID_URL";
                result.Message = "The webhook URL must be an absolute http or https URL";
                return result;
            }

            try
            {
                // Serialize payload
                var jsonPayload = JsonSerializer.Serialize(payload);
                var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                using (var httpClient = _httpClientFactory.CreateClient("WebhookClient"))
                {
                    // Send webhook
                    var response = await httpClient.PostAsync(webhookUrl, content);
                    var responseString = await response.Content.ReadAsStringAsync();

                    if (response.IsSuccessStatusCode)
                    {
                        result.Success = true;
                        result.Data = responseString;
                    }
                    else
                    {
                        result.Code = $"SendWebhookEvent:STATUS_CODE_{(int)response.StatusCode}";
                        result.Message = responseString;
                    }

                    return result;
                }
            }
            catch (Exception ex)
            {
                result.Code = "SendWebhookEvent:EXCEPTION";
                result.Message = ex.Message;
                return result;
            }
        }

        /**
         * 
         *
         * SMS
         * 
         * 
        **/

        public Task SendMessageReceivedEvent(string? webhookUrl, MessageData message)
        {
            return SendMessageEvent(webhookUrl, message, "received");
        }

        public Task SendMessageSentEvent(MessageData message)
        {
            return SendMessageEvent(message.StatusCallbackUrl, message, "sent");
        }

        public Task SendMessageFailedEvent(MessageData message)
        {
            return SendMessageEvent(message.StatusCallbackUrl, message, "failed");
        }

        public Task SendMessageNotConfirmedEvent(MessageData message)
        {
            return SendMessageEvent(message.StatusCallbackUrl, message, "not-confirmed");
        }

        private async Task SendMessageEvent(string? webhookUrl, MessageData message, string messageStatus)
        {
            if (string.IsNullOrWhiteSpace(webhookUrl)) return;

            var payload = new MessageWebhookPayload()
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
                MessageStatus = messageStatus,
                Direction = message.Direction == MessageDirectionEnum.Inbound ? "inbound" : "outbound",
                ErrorInfo = string.IsNullOrEmpty(message.ErrorMessage) ? null : message.ErrorMessage
            };

            var result = await SendWebhookEvent(webhookUrl, payload);
            if (!result.Success)
            {
                _logger.LogWarning($"Message {message.Id}: {messageStatus} webhook failed ({result.Code}).");
            }
        }

        /**
         * 
         *
         * PLANS
         * 
         * 
        **/

        public async Task<bool> SendPlanEvent(string webhookUrl, PlanWebhookPayload payload)
        {
            var result = await SendWebhookEvent(webhookUrl, payload);
            if (!result.Success)
            {
                _logger.LogWarning($"Phone number {payload.PhoneNumberId}: plan webhook failed ({result.Code}).");
            }
            return result.Success;
        }

        
    }
}
