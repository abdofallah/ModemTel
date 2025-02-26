using IqraCore.Entities.Helpers;
using IqraCore.Entities.PhoneNumber;
using IqraCore.Models.Phone.PhoneNumber;
using IqraInfrastructure.Managers.ModemPorts;
using IqraInfrastructure.Repositories.Modem;
using IqraInfrastructure.Repositories.Phone;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

namespace IqraInfrastructure.Managers.Phone
{
    public class PhoneNumberManager
    {
        private readonly PhoneNumberRepository _phoneNumberRepository;
        private readonly ModemRepository _modemRepository;
        private readonly ModemPortsManager _modemPortsManager;
        private readonly ILogger<PhoneNumberManager> _logger;

        public PhoneNumberManager(
            PhoneNumberRepository phoneNumberRepository,
            ModemRepository modemRepository,
            ModemPortsManager modemPortsManager,
            ILogger<PhoneNumberManager> logger)
        {
            _phoneNumberRepository = phoneNumberRepository;
            _modemRepository = modemRepository;
            _modemPortsManager = modemPortsManager;
            _logger = logger;
        }

        public async Task<FunctionReturnResult<List<PhoneNumberResponseModel>>> GetPhoneNumbers(string userId = null)
        {
            var result = new FunctionReturnResult<List<PhoneNumberResponseModel>>();

            try
            {
                var phoneNumbers = await _phoneNumberRepository.GetPhoneNumbers(userId);
                var response = new List<PhoneNumberResponseModel>();

                foreach (var number in phoneNumbers)
                {
                    var model = MapPhoneNumberToResponseModel(number);

                    // Check if modem is online and in use
                    var modem = _modemPortsManager.GetModemByIMEI(number.ModemIMEI);
                    if (modem != null)
                    {
                        model.IsInUse = modem.ModemManager.IsInCall;
                    }

                    response.Add(model);
                }

                result.Success = true;
                result.Data = response;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving phone numbers");
                result.Code = "GetPhoneNumbers:1";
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

                // Check if modem is online and in use
                var modem = _modemPortsManager.GetModemByIMEI(phoneNumber.ModemIMEI);
                if (modem != null)
                {
                    model.IsInUse = modem.ModemManager.IsInCall;
                }

                result.Success = true;
                result.Data = model;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving phone number");
                result.Code = "GetPhoneNumberById:2";
                result.Message = "Error retrieving phone number";
                return result;
            }
        }

        public async Task<FunctionReturnResult<PhoneNumberResponseModel>> CreatePhoneNumber(string userId, PhoneNumberCreateModel model)
        {
            var result = new FunctionReturnResult<PhoneNumberResponseModel>();

            try
            {
                if (string.IsNullOrWhiteSpace(model.FriendlyName))
                {
                    result.Code = "CreatePhoneNumber:1";
                    result.Message = "Friendly name is required";
                    return result;
                }

                if (string.IsNullOrWhiteSpace(model.ModemIMEI))
                {
                    result.Code = "CreatePhoneNumber:2";
                    result.Message = "Modem IMEI is required";
                    return result;
                }

                // Verify modem exists
                var modem = await _modemRepository.GetModemByIMEI(model.ModemIMEI);
                if (modem == null)
                {
                    result.Code = "CreatePhoneNumber:3";
                    result.Message = "Modem not found";
                    return result;
                }

                // Check if modem already has a phone number assigned
                var existingNumber = await _phoneNumberRepository.GetPhoneNumberByModemIMEI(model.ModemIMEI);
                if (existingNumber != null)
                {
                    result.Code = "CreatePhoneNumber:4";
                    result.Message = "Modem already has a phone number assigned";
                    return result;
                }

                // Create new phone number
                var phoneNumber = new PhoneNumberData
                {
                    CountryCode = modem.AssignedNumber.CountryCode,
                    Number = modem.AssignedNumber.Number,
                    FriendlyName = model.FriendlyName,
                    ModemIMEI = model.ModemIMEI,
                    UserId = userId,
                    IsActive = true,
                    WebhookUrl = model.WebhookUrl,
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
                result.Code = "CreatePhoneNumber:6";
                result.Message = "Error creating phone number";
                return result;
            }
        }

        public async Task<FunctionReturnResult<PhoneNumberResponseModel>> UpdatePhoneNumber(string id, PhoneNumberUpdateModel model)
        {
            var result = new FunctionReturnResult<PhoneNumberResponseModel>();

            try
            {
                var phoneNumber = await _phoneNumberRepository.GetPhoneNumberById(id);
                if (phoneNumber == null)
                {
                    result.Code = "UpdatePhoneNumber:1";
                    result.Message = "Phone number not found";
                    return result;
                }

                var update = Builders<PhoneNumberData>.Update
                    .Set(p => p.FriendlyName, model.FriendlyName)
                    .Set(p => p.WebhookUrl, model.WebhookUrl)
                    .Set(p => p.IsActive, model.IsActive)
                    .Set(p => p.UpdatedAt, DateTime.UtcNow);

                var success = await _phoneNumberRepository.UpdatePhoneNumber(id, update);
                if (!success)
                {
                    result.Code = "UpdatePhoneNumber:2";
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
                result.Code = "UpdatePhoneNumber:3";
                result.Message = "Error updating phone number";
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

        public async Task SyncPhoneNumbersWithModems()
        {
            try
            {
                var modems = await _modemRepository.GetModems();
                foreach (var modem in modems)
                {
                    // Skip modems without assigned numbers
                    if (string.IsNullOrWhiteSpace(modem.AssignedNumber.CountryCode) ||
                        string.IsNullOrWhiteSpace(modem.AssignedNumber.Number))
                    {
                        continue;
                    }

                    // Check if phone number exists for this modem
                    var existingNumber = await _phoneNumberRepository.GetPhoneNumberByModemIMEI(modem.IMEI);
                    if (existingNumber == null)
                    {
                        // Create new phone number entry
                        var phoneNumber = new PhoneNumberData
                        {
                            CountryCode = modem.AssignedNumber.CountryCode,
                            Number = modem.AssignedNumber.Number,
                            FriendlyName = modem.FriendlyName,
                            ModemIMEI = modem.IMEI,
                            IsActive = modem.IsEnabled,
                            CreatedAt = DateTime.UtcNow,
                            UpdatedAt = DateTime.UtcNow
                        };

                        await _phoneNumberRepository.InsertPhoneNumber(phoneNumber);
                        _logger.LogInformation($"Created phone number for modem {modem.IMEI}");
                    }
                    else
                    {
                        // Update existing phone number if necessary
                        bool needsUpdate = false;
                        var update = Builders<PhoneNumberData>.Update.Set(p => p.UpdatedAt, DateTime.UtcNow);

                        if (existingNumber.CountryCode != modem.AssignedNumber.CountryCode ||
                            existingNumber.Number != modem.AssignedNumber.Number)
                        {
                            update = update
                                .Set(p => p.CountryCode, modem.AssignedNumber.CountryCode)
                                .Set(p => p.Number, modem.AssignedNumber.Number);
                            needsUpdate = true;
                        }

                        if (existingNumber.IsActive != modem.IsEnabled)
                        {
                            update = update.Set(p => p.IsActive, modem.IsEnabled);
                            needsUpdate = true;
                        }

                        if (needsUpdate)
                        {
                            await _phoneNumberRepository.UpdatePhoneNumber(existingNumber.Id, update);
                            _logger.LogInformation($"Updated phone number for modem {modem.IMEI}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error synchronizing phone numbers with modems");
            }
        }

        private PhoneNumberResponseModel MapPhoneNumberToResponseModel(PhoneNumberData phoneNumber)
        {
            return new PhoneNumberResponseModel
            {
                Id = phoneNumber.Id,
                CountryCode = phoneNumber.CountryCode,
                Number = phoneNumber.Number,
                FriendlyName = phoneNumber.FriendlyName,
                ModemIMEI = phoneNumber.ModemIMEI,
                IsActive = phoneNumber.IsActive,
                WebhookUrl = phoneNumber.WebhookUrl,
                CanMakeCalls = phoneNumber.CanMakeCalls,
                CanSendSms = phoneNumber.CanSendSms,
                CanReceiveCalls = phoneNumber.CanReceiveCalls,
                CanReceiveSms = phoneNumber.CanReceiveSms,
                CreatedAt = phoneNumber.CreatedAt.ToString("o")
            };
        }
    }
}
