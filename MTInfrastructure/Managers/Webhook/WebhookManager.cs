using MTCore.Entities.Webhook;
using Microsoft.Extensions.Logging;
using System.Text;
using System.Text.Json;
using MTCore.Entities.Helpers;
using MTCore.Entities.Phone.Call;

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

        public async Task<FunctionReturnResult<string?>> SendSimpleCallIncomingEvent(CallSessionData callSession)
        {
            var result = new FunctionReturnResult<string?>();

            var webhooksatus = new WebhookStatusPayload()
            {
                CallId = callSession.Id,
                CallStatus = "incoming",
                From = callSession.From,
                To = callSession.To,
                Direction = "inbound",
                Timestamp = DateTime.UtcNow
            };

            var responseResult = await SendWebhookEvent(callSession.StatusCallbackUrl, webhooksatus);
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
                Duration = callSession.DurationSeconds.Value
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

        private async Task<FunctionReturnResult<string?>> SendWebhookEvent(string webhookUrl, WebhookStatusPayload payload)
        {
            var result = new FunctionReturnResult<string?>();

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

        public async Task SendMessageReceivedEvent(string phoneNumberId, string messageId, string from, string to, string body)
        {
            // TODO
        }

        public async Task SendMessageSentEvent(string phoneNumberId, string messageId, string from, string to, string body)
        {
            // TODO
        }

        public async Task SendMessageFailedEvent(string phoneNumberId, string messageId, string from, string to, string body)
        {
            // TODO
        }

        
    }
}
