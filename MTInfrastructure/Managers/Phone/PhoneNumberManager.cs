using MTCore.Entities.Helpers;
using MTCore.Entities.PhoneNumber;
using MTCore.Models.Phone.PhoneNumber;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Repositories.Phone;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using PhoneNumbers;

namespace MTInfrastructure.Managers.Phone
{
    public class PhoneNumberManager
    {
        private readonly PhoneNumberRepository _phoneNumberRepository;
        private readonly ModemPortsManager _modemPortsManager;
        private readonly ILogger<PhoneNumberManager> _logger;

        public PhoneNumberManager(
            PhoneNumberRepository phoneNumberRepository,
            ModemPortsManager modemPortsManager,
            ILogger<PhoneNumberManager> logger)
        {
            _phoneNumberRepository = phoneNumberRepository;
            _modemPortsManager = modemPortsManager;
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

                // Validate Number
                PhoneNumber number = PhoneNumberUtil.GetInstance().Parse(model.PhoneNumber, model.CountryCode);
                if (!PhoneNumberUtil.GetInstance().IsValidNumber(number))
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

                if (!string.IsNullOrWhiteSpace(model.WebhookUrl))
                {
                    if (!Uri.IsWellFormedUriString(model.WebhookUrl, UriKind.Absolute))
                    {
                        result.Code = "CreatePhoneNumber:6";
                        result.Message = "Invalid webhook URL";
                        return result;
                    }
                }

                // Create new phone number
                var phoneNumber = new PhoneNumberData
                {
                    CountryCode = model.CountryCode,
                    Number = model.PhoneNumber,
                    FriendlyName = model.FriendlyName,
                    ModemIMEI = null,
                    UserId = userId,
                    IsActive = true,
                    IncomingCallEventWebhookUrl = model.WebhookUrl,
                    IncomingSMSEventWebhookUrl = model.WebhookUrl,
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
                    result.Code = "CreatePhoneNumber:5";
                    result.Message = "Failed to create phone number";
                    return result;
                }

                result.Success = true;
                result.Data = MapPhoneNumberToResponseModel(phoneNumber);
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

                if (!string.IsNullOrWhiteSpace(model.IncomingCallWebhookUrl))
                {
                    if (!Uri.IsWellFormedUriString(model.IncomingCallWebhookUrl, UriKind.Absolute))
                    {
                        result.Code = "UpdatePhoneNumber:3";
                        result.Message = "Invalid incoming call webhook URL";
                        return result;
                    }
                }

                if (!string.IsNullOrWhiteSpace(model.IncomingSMSWebhookUrl))
                {
                    if (!Uri.IsWellFormedUriString(model.IncomingSMSWebhookUrl, UriKind.Absolute))
                    {
                        result.Code = "UpdatePhoneNumber:3";
                        result.Message = "Invalid incoming sms webhook URL";
                        return result;
                    }
                }

                var update = Builders<PhoneNumberData>.Update
                    .Set(p => p.FriendlyName, model.FriendlyName)
                    .Set(p => p.IncomingCallEventWebhookUrl, model.IncomingCallWebhookUrl)
                    .Set(p => p.IncomingSMSEventWebhookUrl, model.IncomingSMSWebhookUrl)
                    .Set(p => p.IsActive, model.IsActive)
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
                result.Data = MapPhoneNumberToResponseModel(phoneNumber);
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
