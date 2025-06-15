using MTCore.Entities.Helpers;
using MTCore.Entities.Phone.Message;
using MTCore.Models.Phone.Message;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Managers.Webhook;
using MTInfrastructure.Repositories.Phone;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

namespace MTInfrastructure.Managers.Phone
{
    public class MessageManager
    {
        private readonly MessageRepository _messageRepository;
        private readonly PhoneNumberManager _phoneNumberManager;
        private readonly ModemPortsManager _modemPortsManager;
        private readonly WebhookManager _webhookManager;
        private readonly ILogger<MessageManager> _logger;

        public MessageManager(
            MessageRepository messageRepository,
            PhoneNumberManager phoneNumberManager,
            ModemPortsManager modemPortsManager,
            WebhookManager webhookManager,
            ILogger<MessageManager> logger)
        {
            _messageRepository = messageRepository;
            _phoneNumberManager = phoneNumberManager;
            _modemPortsManager = modemPortsManager;
            _webhookManager = webhookManager;
            _logger = logger;
        }

        public async Task<FunctionReturnResult<MessageResponseModel>> SendMessage(string apiKeyId, MessageSendModel model)
        {
            var result = new FunctionReturnResult<MessageResponseModel>();

            try
            {
                // Validate phone number id
                if (string.IsNullOrWhiteSpace(model.PhoneNumberId))
                {
                    result.Code = "SendMessage:PHONE_NUMBER_ID_REQUIRED";
                    result.Message = "Phone number ID is required";
                    return result;
                }

                // Validate destination number
                if (string.IsNullOrWhiteSpace(model.To))
                {
                    result.Code = "SendMessage:DESTINATION_REQUIRED";
                    result.Message = "Destination number is required";
                    return result;
                }

                // Validate message body
                if (string.IsNullOrWhiteSpace(model.Body))
                {
                    result.Code = "SendMessage:BODY_REQUIRED";
                    result.Message = "Message body is required";
                    return result;
                }

                // Check message length
                if (model.Body.Length > 1600)
                {
                    result.Code = "SendMessage:BODY_TOO_LONG";
                    result.Message = "Message body too long (max 1600 characters)";
                    return result;
                }

                // Get phone number from database
                var phoneNumber = await _phoneNumberManager.GetPhoneNumberData(model.PhoneNumberId);
                if (phoneNumber == null)
                {
                    result.Code = "SendMessage:NUMBER_NOT_FOUND";
                    result.Message = "Phone number not found";
                    return result;
                }

                // Check if phone number is active
                if (!phoneNumber.IsActive)
                {
                    result.Code = "SendMessage:NUMBER_NOT_ACTIVE";
                    result.Message = "Phone number is not active";
                    return result;
                }

                // Check if phone number can send messages
                if (!phoneNumber.CanSendSms)
                {
                    result.Code = "SendMessage:NUMBER_NOT_AUTHORIZED";
                    result.Message = "Phone number is not authorized to send messages";
                    return result;
                }

                // Get the modem for this phone number
                var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(phoneNumber.ModemIMEI);
                if (modemInfo == null || modemManager == null)
                {
                    result.Code = "SendMessage:MODEM_NOT_FOUND";
                    result.Message = "Modem not found or not connected";
                    return result;
                }

                // Check if modem is ready
                if (modemManager.State != MTCore.Entities.Modem.ModemStateEnum.Ready)
                {
                    result.Code = "SendMessage:STATUS_NOT_READY";
                    result.Message = "Modem is not in ready state";
                    return result;
                }

                if (modemManager.IsInCall)
                {
                    result.Code = "SendMessage:IN_CALL";
                    result.Message = "Modem is in call";
                    return result;
                }

                // Create message record
                var message = new MessageData
                {
                    PhoneNumberId = model.PhoneNumberId,
                    ModemIMEI = phoneNumber.ModemIMEI,
                    From = $"{phoneNumber.CountryCode}{phoneNumber.Number}",
                    To = model.To,
                    Body = model.Body,
                    Direction = MessageDirectionEnum.Outbound,
                    Status = MessageStatusEnum.Queued,
                    CreatedAt = DateTime.UtcNow,
                    ApiKeyId = apiKeyId
                };

                // Save to database
                var inserted = await _messageRepository.InsertMessage(message);
                if (!inserted)
                {
                    result.Code = "SendMessage:10";
                    result.Message = "Failed to create message record";
                    return result;
                }

                // Send message via modem
                message.Status = MessageStatusEnum.Sending;
                await _messageRepository.UpdateMessage(message.Id,
                    Builders<MessageData>.Update.Set(m => m.Status, MessageStatusEnum.Sending));

                var sendSuccess = await modemManager.SendMessageAsync(model.To, model.Body);
                if (!sendSuccess)
                {
                    // Update message status to Failed
                    await _messageRepository.UpdateMessage(message.Id,
                        Builders<MessageData>.Update
                            .Set(m => m.Status, MessageStatusEnum.Failed)
                            .Set(m => m.ErrorMessage, "Failed to send message via modem"));

                    // Send webhook notification
                    await _webhookManager.SendMessageFailedEvent(
                        message.PhoneNumberId, message.Id, message.From, message.To, message.Body);

                    result.Code = "SendMessage:11";
                    result.Message = "Failed to send message via modem";
                    return result;
                }

                // Update message status to Sent
                var now = DateTime.UtcNow;
                await _messageRepository.UpdateMessage(message.Id,
                    Builders<MessageData>.Update
                        .Set(m => m.Status, MessageStatusEnum.Sent)
                        .Set(m => m.SentAt, now));

                // Send webhook notification
                await _webhookManager.SendMessageSentEvent(
                    message.PhoneNumberId, message.Id, message.From, message.To, message.Body);

                // Format response
                var response = new MessageResponseModel
                {
                    Id = message.Id,
                    PhoneNumberId = message.PhoneNumberId,
                    From = message.From,
                    To = message.To,
                    Body = message.Body,
                    Direction = message.Direction.ToString(),
                    Status = MessageStatusEnum.Sent.ToString(),
                    CreatedAt = message.CreatedAt.ToString("o"),
                    SentAt = now.ToString("o")
                };

                result.Success = true;
                result.Data = response;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending message");
                result.Code = "SendMessage:12";
                result.Message = "Error sending message";
                return result;
            }
        }

        public async Task<FunctionReturnResult<List<MessageResponseModel>>> GetMessages(string phoneNumberId = null, string direction = null, int limit = 100)
        {
            var result = new FunctionReturnResult<List<MessageResponseModel>>();

            try
            {
                // Parse direction if provided
                MessageDirectionEnum? directionEnum = null;
                if (!string.IsNullOrWhiteSpace(direction) && Enum.TryParse<MessageDirectionEnum>(direction, true, out var parsedDirection))
                {
                    directionEnum = parsedDirection;
                }

                // Get messages from repository
                var messages = await _messageRepository.GetMessages(phoneNumberId, directionEnum, limit);
                var response = new List<MessageResponseModel>();

                foreach (var message in messages)
                {
                    response.Add(MapMessageToResponseModel(message));
                }

                result.Success = true;
                result.Data = response;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving messages");
                result.Code = "GetMessages:1";
                result.Message = "Error retrieving messages";
                return result;
            }
        }

        public async Task<FunctionReturnResult<MessageResponseModel>> GetMessageById(string id)
        {
            var result = new FunctionReturnResult<MessageResponseModel>();

            try
            {
                var message = await _messageRepository.GetMessageById(id);
                if (message == null)
                {
                    result.Code = "GetMessageById:1";
                    result.Message = "Message not found";
                    return result;
                }

                result.Success = true;
                result.Data = MapMessageToResponseModel(message);
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving message");
                result.Code = "GetMessageById:2";
                result.Message = "Error retrieving message";
                return result;
            }
        }

        public async Task HandleIncomingMessage(string modemImei, string phoneNumber, string messageText)
        {
            try
            {
                // Get the phone number associated with this modem
                var phoneNumberData = await _phoneNumberManager.GetPhoneNumberByModemIMEI(modemImei);
                if (phoneNumberData == null)
                {
                    _logger.LogWarning($"Received incoming message but no phone number is associated with modem {modemImei}");
                    return;
                }

                // Create message record
                var message = new MessageData
                {
                    PhoneNumberId = phoneNumberData.Id,
                    ModemIMEI = modemImei,
                    From = phoneNumber,
                    To = $"{phoneNumberData.CountryCode}{phoneNumberData.Number}",
                    Body = messageText,
                    Direction = MessageDirectionEnum.Inbound,
                    Status = MessageStatusEnum.Delivered,
                    CreatedAt = DateTime.UtcNow,
                    DeliveredAt = DateTime.UtcNow
                };

                // Save to database
                var inserted = await _messageRepository.InsertMessage(message);
                if (!inserted)
                {
                    _logger.LogError($"Failed to create message record for incoming message from {phoneNumber}");
                    return;
                }

                // Send webhook notification
                await _webhookManager.SendMessageReceivedEvent(
                    phoneNumberData.Id, message.Id, phoneNumber,
                    $"{phoneNumberData.CountryCode}{phoneNumberData.Number}", messageText);

                _logger.LogInformation($"Processed incoming message from {phoneNumber} to modem {modemImei}");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error handling incoming message from {phoneNumber} to modem {modemImei}");
            }
        }

        private MessageResponseModel MapMessageToResponseModel(MessageData message)
        {
            var model = new MessageResponseModel
            {
                Id = message.Id,
                PhoneNumberId = message.PhoneNumberId,
                From = message.From,
                To = message.To,
                Body = message.Body,
                Direction = message.Direction.ToString(),
                Status = message.Status.ToString(),
                CreatedAt = message.CreatedAt.ToString("o")
            };

            if (message.SentAt.HasValue)
            {
                model.SentAt = message.SentAt.Value.ToString("o");
            }

            if (message.DeliveredAt.HasValue)
            {
                model.DeliveredAt = message.DeliveredAt.Value.ToString("o");
            }

            return model;
        }
    }
}
