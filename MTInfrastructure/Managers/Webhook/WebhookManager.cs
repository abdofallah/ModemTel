using MTCore.Entities.Webhook;
using MTInfrastructure.Repositories.Phone;
using Microsoft.Extensions.Logging;
using System.Text;
using System.Text.Json;
using System.Net.Http;

namespace MTInfrastructure.Managers.Webhook
{
    public class WebhookManager
    {
        private readonly PhoneNumberRepository _phoneNumberRepository;
        private readonly ILogger<WebhookManager> _logger;

        private readonly IHttpClientFactory _httpClientFactory;

        public WebhookManager(
            PhoneNumberRepository phoneNumberRepository,
            ILogger<WebhookManager> logger,
            IHttpClientFactory httpClientFactory
        )
        {
            _phoneNumberRepository = phoneNumberRepository;
            _logger = logger;
            _httpClientFactory = httpClientFactory;
        }

        public async Task SendSimpleCallIncomingEvent(string phoneNumberId, string callId, string from, string to)
        {
            var response = await SendWebhookEvent(phoneNumberId, WebhookEventTypeEnum.CallIncoming, new
            {
                event_type = "call.incoming",
                timestamp = DateTime.UtcNow.ToString("o"),
                data = new
                {
                    call_id = callId,
                    from = from,
                    to = to,
                    direction = "inbound"
                }
            });
        }

        public async Task SendCallAnsweredEvent(string phoneNumberId, string callId, string from, string to)
        {
            var response = await SendWebhookEvent(phoneNumberId, WebhookEventTypeEnum.CallAnswered, new
            {
                event_type = "call.answered",
                timestamp = DateTime.UtcNow.ToString("o"),
                data = new
                {
                    call_id = callId,
                    from = from,
                    to = to
                }
            });
        }

        public async Task SendCallEndedEvent(string phoneNumberId, string callId, string from, string to, string? statusCallbackUrl = null)
        {
            string effectiveCallbackUrl = statusCallbackUrl;
            if (string.IsNullOrWhiteSpace(effectiveCallbackUrl))
            {
                var phoneNumber = await _phoneNumberRepository.GetPhoneNumberById(phoneNumberId);
                if (phoneNumber != null && !string.IsNullOrWhiteSpace(phoneNumber.WebhookUrl)) // Assuming WebhookUrl is the fallback
                {
                    effectiveCallbackUrl = phoneNumber.WebhookUrl;
                }
            }
            if (string.IsNullOrWhiteSpace(effectiveCallbackUrl)) return; // No URL to send to

            await SendWebhookEvent(effectiveCallbackUrl, WebhookEventTypeEnum.CallEnded, new
            {
                event_type = "call.ended",
                timestamp = DateTime.UtcNow.ToString("o"),
                data = new { 
                    call_id = callId,
                    from = from,
                    to = to
                }
            });
        }

        public async Task SendCallMissedEvent(string phoneNumberId, string callId, string from, string to)
        {
            var response = await SendWebhookEvent(phoneNumberId, WebhookEventTypeEnum.CallMissed, new
            {
                event_type = "call.missed",
                timestamp = DateTime.UtcNow.ToString("o"),
                data = new
                {
                    call_id = callId,
                    from = from,
                    to = to
                }
            });
        }

        public async Task SendMessageReceivedEvent(string phoneNumberId, string messageId, string from, string to, string body)
        {
            var response = await SendWebhookEvent(phoneNumberId, WebhookEventTypeEnum.MessageReceived, new
            {
                event_type = "message.received",
                timestamp = DateTime.UtcNow.ToString("o"),
                data = new
                {
                    message_id = messageId,
                    from = from,
                    to = to,
                    body = body,
                    received_at = DateTime.UtcNow.ToString("o")
                }
            });
        }

        public async Task SendMessageSentEvent(string phoneNumberId, string messageId, string from, string to, string body)
        {
            var response = await SendWebhookEvent(phoneNumberId, WebhookEventTypeEnum.MessageSent, new
            {
                event_type = "message.sent",
                timestamp = DateTime.UtcNow.ToString("o"),
                data = new
                {
                    message_id = messageId,
                    from = from,
                    to = to,
                    body = body,
                    sent_at = DateTime.UtcNow.ToString("o")
                }
            });
        }

        public async Task SendMessageFailedEvent(string phoneNumberId, string messageId, string from, string to, string body)
        {
            var response = await SendWebhookEvent(phoneNumberId, WebhookEventTypeEnum.MessageFailed, new
            {
                event_type = "message.failed",
                timestamp = DateTime.UtcNow.ToString("o"),
                data = new
                {
                    message_id = messageId,
                    from = from,
                    to = to,
                    body = body,
                    error = "Failed to send message"
                }
            });
        }

        private async Task<HttpResponseMessage?> SendWebhookEvent(string phoneNumberId, WebhookEventTypeEnum eventType, object payload)
        {
            try
            {
                // Get phone number details to get webhook URL
                var phoneNumber = await _phoneNumberRepository.GetPhoneNumberById(phoneNumberId);
                if (phoneNumber == null || string.IsNullOrWhiteSpace(phoneNumber.WebhookUrl))
                {
                    return null;
                }

                // Serialize payload
                var jsonPayload = JsonSerializer.Serialize(payload);
                var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                using (var httpClient = _httpClientFactory.CreateClient("WebhookClient"))
                {
                    // Send webhook
                    var response = await httpClient.PostAsync(phoneNumber.WebhookUrl, content);

                    // Log result
                    if (response.IsSuccessStatusCode)
                    {
                        _logger.LogInformation($"Successfully sent webhook for {eventType} to {phoneNumber.WebhookUrl}");
                    }
                    else
                    {
                        var stringResponse = await response.Content.ReadAsStringAsync();
                        _logger.LogWarning($"Failed to send webhook for {eventType} to {phoneNumber.WebhookUrl}. Status: {response.StatusCode}. Reason: {stringResponse}");
                    }

                    return response;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error sending webhook for {eventType} to phone number {phoneNumberId}");
            }

            return null;
        }
    }
}
