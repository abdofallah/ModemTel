using MTCore.Entities.Helpers;
using MTCore.Entities.PhoneNumber;
using MTCore.Interfaces.Audio;
using MTCore.Models.Audio;
using MTCore.Models.Phone.PhoneNumber;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Live;
using MTInfrastructure.Repositories.Modem;
using MTInfrastructure.Repositories.Phone;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using PhoneNumbers;

namespace MTInfrastructure.Managers.Phone
{
    public class PhoneNumberManager
    {
        private const int MaxAnnouncementLength = 500;

        private readonly PhoneNumberRepository _phoneNumberRepository;
        private readonly ModemPortsManager _modemPortsManager;
        private readonly ModemRepository _modemRepository;
        private readonly IPlanStore _planStore;
        private readonly LiveEventsManager _liveEventsManager;
        private readonly ITTSService _ttsService;
        private readonly ILogger<PhoneNumberManager> _logger;

        public PhoneNumberManager(
            PhoneNumberRepository phoneNumberRepository,
            ModemPortsManager modemPortsManager,
            ModemRepository modemRepository,
            IPlanStore planStore,
            LiveEventsManager liveEventsManager,
            ITTSService ttsService,
            ILogger<PhoneNumberManager> logger)
        {
            _phoneNumberRepository = phoneNumberRepository;
            _modemPortsManager = modemPortsManager;
            _modemRepository = modemRepository;
            _planStore = planStore;
            _liveEventsManager = liveEventsManager;
            _ttsService = ttsService;
            _logger = logger;
        }

        public async Task<FunctionReturnResult<List<PhoneNumberResponseModel>>> GetPhoneNumbers(string? userId = null)
        {
            var result = new FunctionReturnResult<List<PhoneNumberResponseModel>>();

            try
            {
                var phoneNumbers = await _phoneNumberRepository.GetPhoneNumbers(userId);
                var response = new List<PhoneNumberResponseModel>();

                foreach (var number in phoneNumbers)
                {
                    var model = MapPhoneNumberToResponseModel(number);
                    response.Add(model);
                }

                result.Success = true;
                result.Data = response;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving phone numbers");
                result.Code = "GetPhoneNumbers:-1";
                result.Message = "Error retrieving phone numbers";
                return result;
            }
        }

        public async Task<FunctionReturnResult<PhoneNumberResponseModel>> GetPhoneNumberById(string id)
        {
            var result = new FunctionReturnResult<PhoneNumberResponseModel>();

            try
            {
                var phoneNumber = await _phoneNumberRepository.GetPhoneNumberById(id);
                if (phoneNumber == null)
                {
                    result.Code = "GetPhoneNumberById:1";
                    result.Message = "Phone number not found";
                    return result;
                }

                var model = MapPhoneNumberToResponseModel(phoneNumber);

                result.Success = true;
                result.Data = model;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving phone number");
                result.Code = "GetPhoneNumberById:-1";
                result.Message = "Error retrieving phone number";
                return result;
            }
        }

        public async Task<FunctionReturnResult<PhoneNumberResponseModel>> CreatePhoneNumber(string userId, PhoneNumberCreateModel model)
        {
            var result = new FunctionReturnResult<PhoneNumberResponseModel>();

            try
            {
                // Validate model
                if (string.IsNullOrWhiteSpace(model.FriendlyName))
                {
                    result.Code = "CreatePhoneNumber:1";
                    result.Message = "Friendly name is required";
                    return result;
                }

                if (string.IsNullOrWhiteSpace(model.PhoneNumber))
                {
                    result.Code = "CreatePhoneNumber:2";
                    result.Message = "Phone number is required";
                    return result;
                }

                if (string.IsNullOrWhiteSpace(model.CountryCode))
                {
                    result.Code = "CreatePhoneNumber:3";
                    result.Message = "Country code is required";
                    return result;
                }

                model.FriendlyName = model.FriendlyName.Trim();
                model.PhoneNumber = model.PhoneNumber.Trim();
                model.CountryCode = model.CountryCode.Trim();

                // Validate Number
                if (!IsValidNumber(model.CountryCode, model.PhoneNumber))
                {
                    result.Code = "CreatePhoneNumber:4";
                    result.Message = "Invalid phone number";
                    return result;
                }

                var existsNumber = await _phoneNumberRepository.GetPhoneNumberByNumber(model.CountryCode, model.PhoneNumber);
                if (existsNumber != null)
                {
                    result.Code = "CreatePhoneNumber:5";
                    result.Message = "Phone number already exists";
                    return result;
                }

                string? callWebhookUrl = NormalizeUrl(model.IncomingCallWebhookUrl) ?? NormalizeUrl(model.WebhookUrl);
                string? smsWebhookUrl = NormalizeUrl(model.IncomingSMSWebhookUrl) ?? NormalizeUrl(model.WebhookUrl);
                if ((callWebhookUrl != null && !HttpUrl.IsValid(callWebhookUrl)) || (smsWebhookUrl != null && !HttpUrl.IsValid(smsWebhookUrl)))
                {
                    result.Code = "CreatePhoneNumber:6";
                    result.Message = "Webhooks must be http or https URLs";
                    return result;
                }

                // Create new phone number
                var phoneNumber = new PhoneNumberData
                {
                    CountryCode = model.CountryCode,
                    Number = model.PhoneNumber,
                    FriendlyName = model.FriendlyName,
                    ModemIMEI = null,
                    UserId = userId,
                    IsActive = model.IsActive,
                    IncomingCallEventWebhookUrl = callWebhookUrl,
                    IncomingSMSEventWebhookUrl = smsWebhookUrl,
                    CanMakeCalls = true,
                    CanSendSms = true,
                    CanReceiveCalls = true,
                    CanReceiveSms = true,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };

                var success = await _phoneNumberRepository.InsertPhoneNumber(phoneNumber);
                if (!success)
                {
                    result.Code = "CreatePhoneNumber:7";
                    result.Message = "Failed to create phone number";
                    return result;
                }

                result.Success = true;
                result.Data = PublishUpdated(phoneNumber);
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating phone number");
                result.Code = "CreatePhoneNumber:-1";
                result.Message = "Error creating phone number";
                return result;
            }
        }

        public async Task<FunctionReturnResult<PhoneNumberResponseModel>> UpdatePhoneNumber(string id, PhoneNumberUpdateModel model)
        {
            var result = new FunctionReturnResult<PhoneNumberResponseModel>();

            try
            {
                if (string.IsNullOrWhiteSpace(model.FriendlyName))
                {
                    result.Code = "UpdatePhoneNumber:1";
                    result.Message = "Friendly name is required";
                    return result;
                }

                var phoneNumber = await _phoneNumberRepository.GetPhoneNumberById(id);
                if (phoneNumber == null)
                {
                    result.Code = "UpdatePhoneNumber:2";
                    result.Message = "Phone number not found";
                    return result;
                }

                string? callWebhookUrl = NormalizeUrl(model.IncomingCallWebhookUrl);
                if (callWebhookUrl != null && !HttpUrl.IsValid(callWebhookUrl))
                {
                    result.Code = "UpdatePhoneNumber:3";
                    result.Message = "The incoming call webhook must be an http or https URL";
                    return result;
                }

                string? smsWebhookUrl = NormalizeUrl(model.IncomingSMSWebhookUrl);
                if (smsWebhookUrl != null && !HttpUrl.IsValid(smsWebhookUrl))
                {
                    result.Code = "UpdatePhoneNumber:3";
                    result.Message = "The incoming SMS webhook must be an http or https URL";
                    return result;
                }

                string countryCode = string.IsNullOrWhiteSpace(model.CountryCode) ? phoneNumber.CountryCode : model.CountryCode.Trim();
                string number = string.IsNullOrWhiteSpace(model.PhoneNumber) ? phoneNumber.Number : model.PhoneNumber.Trim();
                if (countryCode != phoneNumber.CountryCode || number != phoneNumber.Number)
                {
                    if (!IsValidNumber(countryCode, number))
                    {
                        result.Code = "UpdatePhoneNumber:5";
                        result.Message = "Invalid phone number";
                        return result;
                    }

                    var existingNumber = await _phoneNumberRepository.GetPhoneNumberByNumber(countryCode, number);
                    if (existingNumber != null && existingNumber.Id != phoneNumber.Id)
                    {
                        result.Code = "UpdatePhoneNumber:6";
                        result.Message = "Another phone number record already has this number";
                        return result;
                    }

                    var (_, modemManager) = _modemPortsManager.GetModemByIMEI(phoneNumber.ModemIMEI ?? string.Empty);
                    if (modemManager != null && (modemManager.IsInCall || modemManager.RingingIncomingCall != null))
                    {
                        result.Code = "UpdatePhoneNumber:7";
                        result.Message = "This number is in a call. Change it after the call ends";
                        return result;
                    }
                }

                var update = Builders<PhoneNumberData>.Update
                    .Set(p => p.FriendlyName, model.FriendlyName.Trim())
                    .Set(p => p.CountryCode, countryCode)
                    .Set(p => p.Number, number)
                    .Set(p => p.IncomingCallEventWebhookUrl, callWebhookUrl)
                    .Set(p => p.IncomingSMSEventWebhookUrl, smsWebhookUrl)
                    .Set(p => p.IsActive, model.IsActive)
                    .Set(p => p.CanMakeCalls, model.CanMakeCalls ?? phoneNumber.CanMakeCalls)
                    .Set(p => p.CanSendSms, model.CanSendSms ?? phoneNumber.CanSendSms)
                    .Set(p => p.CanReceiveCalls, model.CanReceiveCalls ?? phoneNumber.CanReceiveCalls)
                    .Set(p => p.CanReceiveSms, model.CanReceiveSms ?? phoneNumber.CanReceiveSms)
                    .Set(p => p.UpdatedAt, DateTime.UtcNow);

                var success = await _phoneNumberRepository.UpdatePhoneNumber(id, update);
                if (!success)
                {
                    result.Code = "UpdatePhoneNumber:4";
                    result.Message = "Failed to update phone number";
                    return result;
                }

                // Get updated phone number
                phoneNumber = await _phoneNumberRepository.GetPhoneNumberById(id);

                result.Success = true;
                result.Data = PublishUpdated(phoneNumber);
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating phone number");
                result.Code = "UpdatePhoneNumber:-1";
                result.Message = "Error updating phone number";
                return result;
            }
        }

        public async Task<FunctionReturnResult<PhoneNumberResponseModel>> SaveRecordingSettings(string id, PhoneNumberRecordingData model)
        {
            var result = new FunctionReturnResult<PhoneNumberResponseModel>();
            var settings = NormalizeRecordingSettings(model);
            if (GetAnnouncementError(settings.Announcement, _ttsService.GetVoices()) is { } error)
            {
                result.Code = $"SaveRecordingSettings:{error.Code}";
                result.Message = error.Message;
                return result;
            }

            try
            {
                if (await _phoneNumberRepository.GetPhoneNumberById(id) == null)
                {
                    result.Code = "SaveRecordingSettings:NOT_FOUND";
                    result.Message = "Phone number not found";
                    return result;
                }

                var update = Builders<PhoneNumberData>.Update.Set(p => p.Recording, settings).Set(p => p.UpdatedAt, DateTime.UtcNow);
                if (!await _phoneNumberRepository.UpdatePhoneNumber(id, update))
                {
                    result.Code = "SaveRecordingSettings:FAILED";
                    result.Message = "Could not save the recording settings";
                    return result;
                }

                result.Success = true;
                result.Data = PublishUpdated(await _phoneNumberRepository.GetPhoneNumberById(id));
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving recording settings");
                result.Code = "SaveRecordingSettings:FAILED";
                result.Message = "Could not save the recording settings";
                return result;
            }
        }

        public static (string Code, string Message)? GetAnnouncementError(RecordingAnnouncementData announcement, List<SpeechVoiceModel> voices)
        {
            if (announcement.Text.Length > MaxAnnouncementLength || (announcement.IsEnabled && announcement.Text.Length == 0))
            {
                return ("INVALID_TEXT", $"Enter an announcement of 1 to {MaxAnnouncementLength} characters");
            }
            if (announcement.IsEnabled && !voices.Any(v => announcement.Voice == null ? v.IsDefault : v.Id == announcement.Voice))
            {
                return ("VOICE_NOT_INSTALLED", announcement.Voice == null ? "The default voice is not installed. Choose another voice" : "This voice is not installed");
            }
            return null;
        }

        public static PhoneNumberRecordingData NormalizeRecordingSettings(PhoneNumberRecordingData model)
        {
            return new PhoneNumberRecordingData
            {
                Incoming = model.Incoming,
                Outgoing = model.Outgoing,
                Announcement = new RecordingAnnouncementData
                {
                    IsEnabled = model.Announcement?.IsEnabled ?? false,
                    Text = model.Announcement?.Text?.Trim() ?? string.Empty,
                    Voice = string.IsNullOrWhiteSpace(model.Announcement?.Voice) ? null : model.Announcement.Voice.Trim()
                }
            };
        }

        public async Task<FunctionReturnResult> DeletePhoneNumber(string id)
        {
            var result = new FunctionReturnResult();

            try
            {
                var phoneNumber = await _phoneNumberRepository.GetPhoneNumberById(id);
                if (phoneNumber == null)
                {
                    result.Code = "DeletePhoneNumber:NOT_FOUND";
                    result.Message = "Phone number not found";
                    return result;
                }

                var modem = await _modemRepository.GetModemByNumberId(id);
                if (modem == null && !string.IsNullOrWhiteSpace(phoneNumber.ModemIMEI))
                {
                    modem = await _modemRepository.GetModemByIMEI(phoneNumber.ModemIMEI);
                }
                if (modem != null || !string.IsNullOrWhiteSpace(phoneNumber.ModemIMEI))
                {
                    result.Code = "DeletePhoneNumber:MODEM_ASSIGNED";
                    result.Message = $"This number is assigned to {modem?.FriendlyName ?? "a modem"}. Unassign it there first";
                    return result;
                }

                if (!await _phoneNumberRepository.DeleteUnassignedPhoneNumber(id))
                {
                    result.Code = "DeletePhoneNumber:FAILED";
                    result.Message = "Could not delete the phone number";
                    return result;
                }

                await _planStore.DeletePlan(id);
                _liveEventsManager.Publish("number.deleted", new { id });

                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting phone number");
                result.Code = "DeletePhoneNumber:FAILED";
                result.Message = "Could not delete the phone number";
                return result;
            }
        }

        public async Task<FunctionReturnResult<PhoneNumberResponseModel>> GetPhoneNumberByCountryCodeAndNumber(string userId, string countryCode, string number)
        {
            var result = new FunctionReturnResult<PhoneNumberResponseModel>();
            try
            {
                var phoneNumber = await _phoneNumberRepository.GetPhoneNumberByCountryCodeAndNumber(userId, countryCode, number);
                if (phoneNumber == null)
                {
                    result.Code = "GetPhoneNumberByCountryCodeAndNumber:1";
                    result.Message = "Phone number not found";
                    return result;
                }

                var model = MapPhoneNumberToResponseModel(phoneNumber);

                result.Success = true;
                result.Data = model;
                return result;
            }
            catch (Exception ex)
            {
                result.Code = "GetPhoneNumberByCountryCodeAndNumber:-1";
                result.Message = $"Error retrieving phone number: {ex.Message}";
                return result;
            }
        }

        public async Task<PhoneNumberData> GetPhoneNumberByModemIMEI(string imei)
        {
            return await _phoneNumberRepository.GetPhoneNumberByModemIMEI(imei);
        }

        public async Task<PhoneNumberData> GetPhoneNumberData(string id)
        {
            return await _phoneNumberRepository.GetPhoneNumberById(id);
        }

        public async Task UpdatePhoneNumberModem(string phoneNumberId, string? modemIMEI)
        {
            var update = Builders<PhoneNumberData>.Update.Set(p => p.ModemIMEI, modemIMEI);
            await _phoneNumberRepository.UpdatePhoneNumber(phoneNumberId, update);

            var phoneNumber = await _phoneNumberRepository.GetPhoneNumberById(phoneNumberId);
            if (phoneNumber != null) PublishUpdated(phoneNumber);
        }

        public static bool IsValidNumber(string countryCode, string number)
        {
            try
            {
                var numberUtil = PhoneNumberUtil.GetInstance();
                return numberUtil.IsValidNumber(numberUtil.Parse(number, countryCode));
            }
            catch (NumberParseException)
            {
                return false;
            }
        }

        private static string? NormalizeUrl(string? url)
        {
            return string.IsNullOrWhiteSpace(url) ? null : url.Trim();
        }

        private PhoneNumberResponseModel PublishUpdated(PhoneNumberData phoneNumber)
        {
            var model = MapPhoneNumberToResponseModel(phoneNumber);
            _liveEventsManager.Publish("number.updated", model);
            return model;
        }

        private PhoneNumberResponseModel MapPhoneNumberToResponseModel(PhoneNumberData phoneNumber)
        {
            var model = new PhoneNumberResponseModel
            {
                Id = phoneNumber.Id,
                CountryCode = phoneNumber.CountryCode,
                Number = phoneNumber.Number,
                FriendlyName = phoneNumber.FriendlyName,
                ModemIMEI = phoneNumber.ModemIMEI,
                IsActive = phoneNumber.IsActive,
                IncomingCallEventWebhookUrl = phoneNumber.IncomingCallEventWebhookUrl,
                IncomingSMSEventWebhookUrl = phoneNumber.IncomingSMSEventWebhookUrl,
                CanMakeCalls = phoneNumber.CanMakeCalls,
                CanSendSms = phoneNumber.CanSendSms,
                CanReceiveCalls = phoneNumber.CanReceiveCalls,
                CanReceiveSms = phoneNumber.CanReceiveSms,
                Recording = phoneNumber.Recording,
                CreatedAt = phoneNumber.CreatedAt.ToString("o")
            };

            if (!string.IsNullOrWhiteSpace(phoneNumber.ModemIMEI))
            {
                var (modem, modemManager) = _modemPortsManager.GetModemByIMEI(phoneNumber.ModemIMEI);
                if (modem != null)
                {
                    model.IsInUse = modemManager.IsInCall;
                }
            }

            return model;
        }
    }
}
