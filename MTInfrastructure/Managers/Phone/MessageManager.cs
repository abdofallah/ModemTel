using MTCore.Entities.Helpers;
using MTCore.Entities.Modem.Events;
using MTCore.Entities.Phone.Message;
using MTCore.Models.Phone.Message;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Managers.Webhook;
using MTInfrastructure.Plans;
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
        private readonly PlanManager _planManager;
        private readonly BalanceCheckGate _balanceCheckGate;
        private readonly ILogger<MessageManager> _logger;

        public MessageManager(
            MessageRepository messageRepository,
            PhoneNumberManager phoneNumberManager,
            ModemPortsManager modemPortsManager,
            WebhookManager webhookManager,
            PlanManager planManager,
            BalanceCheckGate balanceCheckGate,
            ILogger<MessageManager> logger)
        {
            _messageRepository = messageRepository;
            _phoneNumberManager = phoneNumberManager;
            _modemPortsManager = modemPortsManager;
            _webhookManager = webhookManager;
            _planManager = planManager;
            _balanceCheckGate = balanceCheckGate;
            _logger = logger;
        }

        public async Task<FunctionReturnResult<MessageResponseModel>> SendMessage(string apiKeyId, MessageSendModel model)
        {
            var result = new FunctionReturnResult<MessageResponseModel>();
            string? usedModemImei = null;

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

                if (!string.IsNullOrWhiteSpace(model.StatusCallback) && !HttpUrl.IsValid(model.StatusCallback))
                {
                    result.Code = "SendMessage:INVALID_STATUS_CALLBACK";
                    result.Message = "Status callback must be an http or https URL";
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

                if (!await _balanceCheckGate.EnterUse(phoneNumber.ModemIMEI, false))
                {
                    result.Code = PlanCodes.ModemBusy;
                    result.Message = "The modem is checking the balance on 2G. Try again in a minute";
                    return result;
                }
                usedModemImei = phoneNumber.ModemIMEI;

                // Create message record
                var message = new MessageData
                {
                    PhoneNumberId = model.PhoneNumberId,
                    ModemIMEI = phoneNumber.ModemIMEI,
                    From = PhoneNumberFormatter.ToE164(phoneNumber.CountryCode, phoneNumber.Number),
                    To = model.To,
                    Body = model.Body,
                    Direction = MessageDirectionEnum.Outbound,
                    Status = MessageStatusEnum.Queued,
                    CreatedAt = DateTime.UtcNow,
                    ApiKeyId = apiKeyId,
                    StatusCallbackUrl = string.IsNullOrWhiteSpace(model.StatusCallback) ? null : model.StatusCallback.Trim()
                };

                int parts = SmsParts.Count(model.Body);
                var planResult = await _planManager.AllowSms(phoneNumber.Id, message.Id, model.To, parts);
                if (!planResult.Success)
                {
                    result.Code = planResult.Code;
                    result.Message = planResult.Message;
                    return result;
                }

                // Save to database
                var inserted = await _messageRepository.InsertMessage(message);
                if (!inserted)
                {
                    await _planManager.Finish(phoneNumber.Id, message.Id, null);
                    result.Code = "SendMessage:10";
                    result.Message = "Failed to create message record";
                    return result;
                }

                // Send message via modem
                message.Status = MessageStatusEnum.Sending;
                await _messageRepository.UpdateMessage(message.Id,
                    Builders<MessageData>.Update.Set(m => m.Status, MessageStatusEnum.Sending));

                var sendResult = await modemManager.SendMessageAsync(model.To, model.Body);
                bool isUnconfirmed = sendResult.Code == "NOT_CONFIRMED";
                await _planManager.Finish(phoneNumber.Id, message.Id, sendResult.Data > 0 ? sendResult.Data : null);
                if (!sendResult.Success)
                {
                    string sendError = sendResult.Message ?? "Failed to send message via modem";

                    message.Status = isUnconfirmed ? MessageStatusEnum.NotConfirmed : MessageStatusEnum.Failed;
                    message.ErrorMessage = sendError;
                    await _messageRepository.UpdateMessage(message.Id,
                        Builders<MessageData>.Update
                            .Set(m => m.Status, message.Status)
                            .Set(m => m.ErrorMessage, sendError));

                    if (isUnconfirmed)
                    {
                        _webhookManager.SendMessageNotConfirmedEvent(message).FireAndForget(_logger);
                        result.Success = true;
                        result.Data = MapMessageToResponseModel(message);
                        return result;
                    }

                    // Send webhook notification
                    _webhookManager.SendMessageFailedEvent(message).FireAndForget(_logger);

                    result.Code = sendResult.Code == "SMS_FORMAT_REFUSED" ? "SendMessage:SMS_FORMAT_REFUSED" : "SendMessage:11";
                    result.Message = sendError;
                    return result;
                }

                // Update message status to Sent
                var now = DateTime.UtcNow;
                await _messageRepository.UpdateMessage(message.Id,
                    Builders<MessageData>.Update
                        .Set(m => m.Status, MessageStatusEnum.Sent)
                        .Set(m => m.SentAt, now));

                message.Status = MessageStatusEnum.Sent;
                message.SentAt = now;

                // Send webhook notification
                _webhookManager.SendMessageSentEvent(message).FireAndForget(_logger);

                // Format response
                var response = new MessageResponseModel
                {
                    Id = message.Id,
                    PhoneNumberId = message.PhoneNumberId,
                    From = message.From,
                    To = message.To,
                    Body = message.Body,
                    Parts = parts,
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
            finally
            {
                if (usedModemImei != null) _balanceCheckGate.LeaveUse(usedModemImei);
            }
        }

        public async Task<FunctionReturnResult<List<MessageResponseModel>>> GetMessages(IReadOnlyCollection<string>? allowedNumberIds, string phoneNumberId = null, string direction = null, int limit = 100)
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
                var messages = await _messageRepository.GetMessages(allowedNumberIds, phoneNumberId, directionEnum, limit);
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

        public async Task<bool> HandleIncomingMessage(string modemImei, MessageEventArgs args)
        {
            string phoneNumber = args.PhoneNumber;
            try
            {
                var stored = args.MessageId == null ? null : await _messageRepository.GetMessageById(args.MessageId);
                if (stored != null && args.IsFromStorage)
                {
                    var number = await _phoneNumberManager.GetPhoneNumberByModemIMEI(modemImei);
                    if (number?.Id == stored.PhoneNumberId) await _webhookManager.SendMessageReceivedEvent(number.IncomingSMSEventWebhookUrl, stored);
                    return true;
                }
                if (stored != null) return await CompleteMessage(stored, args);

                // Get the phone number associated with this modem
                var phoneNumberData = await _phoneNumberManager.GetPhoneNumberByModemIMEI(modemImei);
                if (phoneNumberData == null)
                {
                    _logger.LogWarning($"Received incoming message but no phone number is associated with modem {modemImei}");
                    return true;
                }

                if (!phoneNumberData.CanReceiveSms)
                {
                    _logger.LogInformation($"Ignored an incoming message on modem {modemImei}: its phone number is set to not receive messages.");
                    return true;
                }

                // Create message record
                var message = new MessageData
                {
                    PhoneNumberId = phoneNumberData.Id,
                    ModemIMEI = modemImei,
                    From = phoneNumber,
                    To = PhoneNumberFormatter.ToE164(phoneNumberData.CountryCode, phoneNumberData.Number),
                    Body = args.Message,
                    IsIncomplete = args.IsIncomplete,
                    PartsReceived = args.PartsReceived,
                    PartsExpected = args.PartsExpected,
                    HasUnreadableText = args.HasUnreadableText,
                    Direction = MessageDirectionEnum.Inbound,
                    Status = MessageStatusEnum.Delivered,
                    CreatedAt = DateTime.UtcNow,
                    DeliveredAt = DateTime.UtcNow
                };

                if (args.MessageId != null) message.Id = args.MessageId;

                // Save to database
                var inserted = await _messageRepository.InsertMessage(message);
                if (!inserted)
                {
                    _logger.LogError($"Failed to create message record for incoming message from {phoneNumber}");
                    return false;
                }

                // Send webhook notification
                await _webhookManager.SendMessageReceivedEvent(phoneNumberData.IncomingSMSEventWebhookUrl, message);

                _logger.LogInformation($"Processed incoming message from {phoneNumber} to modem {modemImei}");
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error handling incoming message from {phoneNumber} to modem {modemImei}");
                return false;
            }
        }

        private async Task<bool> CompleteMessage(MessageData message, MessageEventArgs args)
        {
            if (message.PartsReceived >= args.PartsReceived) return true;

            message.Body = args.Message;
            message.IsIncomplete = args.IsIncomplete;
            message.PartsReceived = args.PartsReceived;
            message.HasUnreadableText = args.HasUnreadableText;
            await _messageRepository.UpdateMessage(message.Id,
                Builders<MessageData>.Update
                    .Set(m => m.Body, message.Body)
                    .Set(m => m.IsIncomplete, message.IsIncomplete)
                    .Set(m => m.PartsReceived, message.PartsReceived)
                    .Set(m => m.HasUnreadableText, message.HasUnreadableText));

            var phoneNumber = await _phoneNumberManager.GetPhoneNumberByModemIMEI(message.ModemIMEI);
            if (phoneNumber?.Id == message.PhoneNumberId) await _webhookManager.SendMessageReceivedEvent(phoneNumber.IncomingSMSEventWebhookUrl, message);
            return true;
        }

        private MessageResponseModel MapMessageToResponseModel(MessageData message)
        {
            var model = new MessageResponseModel
            {
                Id = message.Id,
                PhoneNumberId = message.PhoneNumberId,
                From = message.Direction == MessageDirectionEnum.Outbound ? PhoneNumberFormatter.NormalizeStored(message.From) : message.From,
                To = message.Direction == MessageDirectionEnum.Inbound ? PhoneNumberFormatter.NormalizeStored(message.To) : message.To,
                Body = message.Body,
                IsIncomplete = message.IsIncomplete,
                PartsReceived = message.PartsReceived,
                PartsExpected = message.PartsExpected,
                HasUnreadableText = message.HasUnreadableText,
                Parts = message.Direction == MessageDirectionEnum.Outbound ? SmsParts.Count(message.Body) : null,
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
