using IqraCore.Entities.Helpers;
using IqraCore.Entities.Modem;
using IqraCore.Models.Modem;
using IqraInfrastructure.Managers.ModemPorts;
using IqraInfrastructure.Repositories.Modem;
using MongoDB.Driver;
using PhoneNumbers;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace IqraInfrastructure.Managers.Modem
{
    public class ModemManager
    {
        private readonly ModemRepository _modemRepository;
        private readonly ModemLogsRepository _modemLogsRepository;
        private readonly ModemPortsManager _modemPortsManager;

        public ModemManager(ModemRepository modemRepository, ModemLogsRepository modemLogsRepository, ModemPortsManager modemPortsManager)
        {
            _modemRepository = modemRepository;
            _modemLogsRepository = modemLogsRepository;
            _modemPortsManager = modemPortsManager;
        }

        public async Task<FunctionReturnResult<ModemData?>> GetModemDataFromDatabase(string imei)
        {
            var result = new FunctionReturnResult<ModemData?>();

            try
            {
                var modem = await _modemRepository.GetModemByIMEI(imei);
                result.Data = modem;
                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                result.Code = "GetModemDataFromDatabase:1";
                result.Message = ex.Message;
                return result;
            }
        }

        public async Task<FunctionReturnResult<ModemData?>> GetModemDataFromDatabaseByNumber(string CountryCode, string Number)
        {
            var result = new FunctionReturnResult<ModemData?>();

            try
            {
                var modem = await _modemRepository.GetModemByNumber(CountryCode, Number);
                result.Data = modem;
                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                result.Code = "GetModemDataFromDatabaseByNumber:1";
                result.Message = ex.Message;
                return result;
            }
        }

        public async Task<FunctionReturnResult<List<ModemModel>?>> GetModemListAsModel()
        {
            var result = new FunctionReturnResult<List<ModemModel>?>();

            var databaseModems = await _modemRepository.GetModems();
            if (databaseModems == null)
            {
                result.Code = "GetModemListAsModel:1";
                result.Message = "Modems not found in database";
                return result;
            }

            var currentDetectedModems = _modemPortsManager.GetAllModems();
            if (currentDetectedModems == null)
            {
                result.Code = "GetModemListAsModel:2";
                result.Message = "Modems not found in service";
                return result;
            }

            List<ModemModel> modemModelList = new List<ModemModel>();
            foreach (var dbModem in databaseModems)
            {
                ModemModel currentModemModel = new ModemModel()
                {
                    IMEI = dbModem.IMEI,
                    AssignedNumber = new ModemAssignedNumberModel()
                    {
                        CountryCode = dbModem.AssignedNumber.CountryCode,
                        Number = dbModem.AssignedNumber.Number
                    },
                    FriendlyName = dbModem.FriendlyName,
                    IsEnabled = dbModem.IsEnabled,
                    LastSeenConnected = dbModem.LastSeenConnected,
                    LastSeenReady = dbModem.LastSeenReady
                };

                var currentDetectedModem = currentDetectedModems.FirstOrDefault(x => x.IMEI == dbModem.IMEI);
                if (currentDetectedModem != null)
                {
                    currentModemModel.PortId = currentDetectedModem.ParentPort;
                    currentModemModel.State = currentDetectedModem.ModemManager.State;
                    currentModemModel.SimState = currentDetectedModem.ModemManager.SimState;

                    if (currentModemModel.State == ModemStateEnum.Ready)
                    {
                        if (currentModemModel.SimState != ModemSimStateEnum.Unknown || currentModemModel.State != ModemStateEnum.Error)
                        {
                            currentModemModel.OperatorName = currentDetectedModem.ModemManager.NetworkOperator;
                            currentModemModel.SignalStrength = currentDetectedModem.ModemManager.SignalStrength;
                        }

                        if (currentModemModel.SimState == ModemSimStateEnum.Ready)
                        {
                            currentModemModel.IsInCall = currentDetectedModem.ModemManager.IsInCall;
                            currentModemModel.IsUSSDSessionActive = currentDetectedModem.ModemManager.IsUSSDSessionActive;
                        }
                    }
                }

                modemModelList.Add(currentModemModel);
            }

            result.Success = true;
            result.Data = modemModelList;
            return result;
        }

        public async Task<FunctionReturnResult<List<ModemLogModel>?>> GetModemLogs(string imei, ModemLogsRequestModel request)
        {
            var result = new FunctionReturnResult<List<ModemLogModel>?>();

            try
            {
                // Verify modem exists in database
                var modem = await _modemRepository.GetModemByIMEI(imei);
                if (modem == null)
                {
                    result.Code = "1";
                    result.Message = "Modem not found";
                    return result;
                }

                // Get logs from repository
                var logs = await _modemLogsRepository.GetModemLogs(imei, request.Since, request.Until, request.MaxLogs);

                // Convert to models
                var logModels = logs.Select(log => new ModemLogModel
                {
                    Type = log.Type.ToString(),
                    Message = log.Message,
                    Timestamp = log.Timestamp,
                    RelatedCommand = log.RelatedCommand,
                    IsUserGenerated = log.IsUserGenerated
                }).ToList();

                result.Success = true;
                result.Data = logModels;
                return result;
            }
            catch (Exception ex)
            {
                result.Code = "2";
                result.Message = "Error retrieving modem logs";
                return result;
            }
        }

        private readonly List<string> NotAllowedATCommands = new List<string>()
        {
            "ATE",
            //"AT+CUSD",
            "ATD",
            //"ATH",
            "ATA",
            "AT+CMGF",
            "AT+CMGS",
            "AT+CMGL",
            "AT+CMGD",
            "AT+CSCS",
            "AT+CPIN"
        };

        public async Task<FunctionReturnResult<List<string>?>> SendModemCommand(string imei, ModemCommandRequestModel request)
        {
            var result = new FunctionReturnResult<List<string>?>();

            try
            {
                // Get modem from ModemPortsManager
                var modem = _modemPortsManager.GetModemByIMEI(imei);
                if (modem == null)
                {
                    result.Code = "1";
                    result.Message = "Modem not found or not connected";
                    return result;
                }

                if (modem.ModemManager.State != ModemStateEnum.Ready)
                {
                    result.Code = "2";
                    result.Message = "Modem is not in ready state";
                    return result;
                }

                (bool success, List<string>? response) commandResult;

                // Handle command based on type
                if (request.Type == "at")
                {
                    if (NotAllowedATCommands.Any(x => x.ToLower() == request.Command.Trim().ToLower()))
                    {
                        result.Code = "3";
                        result.Message = "Command not allowed";
                        return result;
                    }

                    var response = await modem.ModemManager.SendCommand(request.Command, 5000, true, false, "user");
                    commandResult = response;
                }
                else if (request.Type == "ussd")
                {
                    // Clean USSD code
                    var ussdCode = request.Command.Trim();
                    if (!ussdCode.StartsWith("*") && !ussdCode.StartsWith("#") || !ussdCode.EndsWith("*") && !ussdCode.EndsWith("#"))
                    {
                        result.Code = "4";
                        result.Message = "Invalid USSD code format";
                        return result;
                    }

                    commandResult = await modem.ModemManager.SendUssdCode(ussdCode, "user");
                }
                else
                {
                    result.Code = "5";
                    result.Message = "Unsupported command type";
                    return result;
                }

                if (!commandResult.success)
                {
                    result.Code = "6";
                    result.Message = "Command execution failed";
                    return result;
                }

                result.Success = true;
                result.Data = commandResult.response;
                return result;
            }
            catch (Exception ex)
            {
                result.Code = "7";
                result.Message = "Error executing command";
                return result;
            }
        }

        public async Task<FunctionReturnResult<bool>> EndModemCall(string imei)
        {
            var result = new FunctionReturnResult<bool>();

            try
            {
                var modem = _modemPortsManager.GetModemByIMEI(imei);
                if (modem == null)
                {
                    result.Code = "1";
                    result.Message = "Modem not found or not connected";
                    return result;
                }

                if (!modem.ModemManager.IsInCall)
                {
                    result.Code = "2";
                    result.Message = "Modem is not in a call";
                    return result;
                }

                var success = await modem.ModemManager.EndCall();
                if (!success)
                {
                    result.Code = "3";
                    result.Message = "Failed to end call";
                    return result;
                }

                result.Success = true;
                result.Data = true;
                return result;
            }
            catch (Exception ex)
            {
                result.Code = "4";
                result.Message = "Error ending call";
                return result;
            }
        }

        public async Task<FunctionReturnResult<bool>> CancelUssdSession(string imei)
        {
            var result = new FunctionReturnResult<bool>();

            try
            {
                var modem = _modemPortsManager.GetModemByIMEI(imei);
                if (modem == null)
                {
                    result.Code = "1";
                    result.Message = "Modem not found or not connected";
                    return result;
                }

                if (!modem.ModemManager.IsUSSDSessionActive)
                {
                    result.Code = "2";
                    result.Message = "Modem is not in a USSD session";
                    return result;
                }

                var success = await modem.ModemManager.CancelUssdSession();
                if (!success)
                {
                    result.Code = "3";
                    result.Message = "Failed to cancel USSD session";
                    return result;
                }

                result.Success = true;
                result.Data = true;
                return result;
            }
            catch (Exception ex)
            {
                result.Code = "4";
                result.Message = "Error canceling USSD session";
                return result;
            }
        }

        public async Task<FunctionReturnResult> SaveModemConfiguration(string imei, ModemConfigurationSaveModel model)
        {
            var result = new FunctionReturnResult();

            if (
                (!string.IsNullOrWhiteSpace(model.AssignedNumber.Number) && string.IsNullOrWhiteSpace(model.AssignedNumber.CountryCode))
                ||
                (string.IsNullOrWhiteSpace(model.AssignedNumber.Number) && !string.IsNullOrWhiteSpace(model.AssignedNumber.CountryCode))
                )
            {
                result.Code = "SaveModemConfiguration:1";
                result.Message = "Please provide a complete and valid assigned number";
                return result;
            }
            else
            {
                PhoneNumber parsedPhoneNumber = PhoneNumberUtil.GetInstance().Parse(model.AssignedNumber.Number, model.AssignedNumber.CountryCode);
                if (!PhoneNumberUtil.GetInstance().IsValidNumber(parsedPhoneNumber))
                {
                    result.Code = "SaveModemConfiguration:2";
                    result.Message = "Number validation failed for specified country";
                    return result;
                }

                var modemExists = await GetModemDataFromDatabaseByNumber(model.AssignedNumber.CountryCode, model.AssignedNumber.Number);
                if (!modemExists.Success)
                {
                    result.Code = "SaveModemConfiguration:3";
                    result.Message = "Failed to check if modem with number exists already";
                    return result;
                }

                if (modemExists.Data != null && modemExists.Data.IMEI != imei)
                {
                    result.Code = "SaveModemConfiguration:4";
                    result.Message = $"Number already assigned to model with imei {modemExists.Data.IMEI}";
                    return result;
                }
            }

            if (string.IsNullOrWhiteSpace(model.FriendlyName))
            {
                result.Code = "SaveModemConfiguration:5";
                result.Message = "Please provide a friendly name";
                return result;
            }

            var updateDefinition = Builders<ModemData>.Update
                .Set(d => d.AssignedNumber.CountryCode, model.AssignedNumber.CountryCode)
                .Set(d => d.AssignedNumber.Number, model.AssignedNumber.Number)
                .Set(d => d.IsEnabled, model.IsEnabled)
                .Set(d => d.FriendlyName, model.FriendlyName);

            var updateResult = await _modemRepository.UpdateModemByDefinition(imei, updateDefinition);
            if (!updateResult)
            {
                result.Code = "SaveModemConfiguration:6";
                result.Message = "Failed to update modem configuration";
                return result;
            }

            result.Success = true;
            return result;
        }
    }
}
