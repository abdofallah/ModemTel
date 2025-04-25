using MTCore.Entities.Helpers;
using MTCore.Entities.Modem;
using MTCore.Entities.PhoneNumber;
using MTCore.Models.Modem;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Managers.Phone;
using MTInfrastructure.Repositories.Modem;
using MongoDB.Driver;
using MTCore.Entities.Phone.Call;
using MTInfrastructure.Repositories.Phone;

namespace MTInfrastructure.Managers.Modem
{
    public class ModemManager
    {
        private readonly ModemRepository _modemRepository;
        private readonly ModemLogsRepository _modemLogsRepository;
        private readonly ModemPortsManager _modemPortsManager;
        private readonly PhoneNumberManager _phoneNumberManager;
        private readonly CallSessionRepository _callSessionRepository;

        private readonly List<string> NotAllowedATCommands = new List<string>()
        {
            "ATE",
            "AT+CUSD",
            "ATD",
            "ATH",
            "ATA",
            "AT+CMGF",
            "AT+CMGS",
            "AT+CMGL",
            "AT+CMGD",
            "AT+CSCS",
            "AT+CPIN",
            "AT+CFUN",
            "AT+CLVL",
            "AT+CLIP",
            "AT+COLP",
            "AT+CNMI",
            "AT+VTS",
            "AT+CHUP"
        };

        public ModemManager(ModemRepository modemRepository, ModemLogsRepository modemLogsRepository, ModemPortsManager modemPortsManager, PhoneNumberManager phoneNumberManager, CallSessionRepository callSessionRepository)
        {
            _modemRepository = modemRepository;
            _modemLogsRepository = modemLogsRepository;
            _modemPortsManager = modemPortsManager;
            _phoneNumberManager = phoneNumberManager;
            _callSessionRepository = callSessionRepository;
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

        public async Task<FunctionReturnResult<ModemData?>> GetModemDataFromDatabaseByNumberId(string phoneNumberId)
        {
            var result = new FunctionReturnResult<ModemData?>();

            try
            {
                var modem = await _modemRepository.GetModemByNumberId(phoneNumberId);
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

            List<ModemModel> modemModelList = new List<ModemModel>();
            foreach (var dbModem in databaseModems)
            {
                ModemModel currentModemModel = new ModemModel()
                {
                    IMEI = dbModem.IMEI,
                    AssignedPhoneNumberId = dbModem.AssignedPhoneNumberId,
                    FriendlyName = dbModem.FriendlyName,
                    IsEnabled = dbModem.IsEnabled,
                    LastSeenConnected = dbModem.LastSeenConnected,
                    LastSeenReady = dbModem.LastSeenReady
                };

                if (currentDetectedModems.TryGetValue(dbModem.IMEI, out var currentDetectedModem) && currentDetectedModem.modemInfo != null && currentDetectedModem.modemManager != null)
                {
                    currentModemModel.PortId = currentDetectedModem.modemInfo.ParentIdentifier;
                    currentModemModel.State = currentDetectedModem.modemManager.State;
                    currentModemModel.SimState = currentDetectedModem.modemManager.SimState;

                    if (currentModemModel.State == ModemStateEnum.Ready)
                    {
                        currentModemModel.OperatorName = currentDetectedModem.modemManager.NetworkOperator;
                        currentModemModel.SignalStrength = currentDetectedModem.modemManager.SignalStrength;
                        currentModemModel.IsInCall = currentDetectedModem.modemManager.IsInCall;
                        currentModemModel.IsUSSDSessionActive = currentDetectedModem.modemManager.IsUssdSessionActive;
                    }
                }
                else // Modem in DB but not detected/managed
                {
                    currentModemModel.State = ModemStateEnum.Unknown; // Or Initializing? Disconnected seems better
                    currentModemModel.SimState = ModemSimStateEnum.Unknown;
                    currentModemModel.OperatorName = string.Empty;
                    currentModemModel.SignalStrength = 0;
                    currentModemModel.IsInCall = false;
                    currentModemModel.IsUSSDSessionActive = false;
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

        public async Task<FunctionReturnResult<List<string>?>> SendModemCommand(string imei, ModemCommandRequestModel request)
        {
            var result = new FunctionReturnResult<List<string>?>();

            try
            {
                // Get modem from ModemPortsManager
                var (modem, modemManager) = _modemPortsManager.GetModemByIMEI(imei);
                if (modem == null)
                {
                    result.Code = "1";
                    result.Message = "Modem not found or not connected";
                    return result;
                }

                if (modemManager.State != ModemStateEnum.Ready)
                {
                    result.Code = "2";
                    result.Message = "Modem is not in ready state";
                    return result;
                }

                (bool success, List<string>? response) commandResult;

                // Handle command based on type
                if (request.Type == "at")
                {
                    string commandToCheck = request.Command.Split('?')[0].Split('=')[0].Trim();
                    if (NotAllowedATCommands.Any(x => x.Equals(commandToCheck, StringComparison.OrdinalIgnoreCase)))
                    {
                        result.Code = "3";
                        result.Message = $"Command '{commandToCheck}' not allowed via this method.";
                        return result;
                    }

                    var responseTuple = await modemManager.SendCommandAsync(request.Command, 5000, true, false, "user");
                    commandResult = (responseTuple.success, responseTuple.response);
                }
                else if (request.Type == "ussd")
                {
                    var ussdCode = request.Command.Trim();
                    if (!ussdCode.StartsWith("*") && !ussdCode.StartsWith("#"))
                    {
                        result.Code = "4";
                        result.Message = "Invalid USSD code format (should start with * or #)";
                        return result;
                    }
                    commandResult = await modemManager.SendUssdCodeAsync(ussdCode, "user");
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
                    result.Data = commandResult.response;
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

        public async Task<FunctionReturnResult> EndModemCall(string imei)
        {
            var result = new FunctionReturnResult();

            try
            {
                var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(imei);
                if (modemInfo == null || modemManager == null)
                {
                    result.Code = "1";
                    result.Message = "Modem not found or not connected";
                    return result;
                }

                if (!modemManager.IsInCall)
                {
                    // Check if maybe ringing?
                    var call = await _callSessionRepository.GetActiveCallSessionByModemIMEI(imei);
                    if (call == null || (call.Status != CallStatusEnum.RingingIncoming && call.Status != CallStatusEnum.RingingOutgoing))
                    {
                        result.Code = "2";
                        result.Message = "Modem is not in an active or ringing call";
                        return result;
                    }
                    // If ringing, try ending ringing calls
                    var successRinging = await modemManager.EndRingingCallsAsync();
                    if (!successRinging)
                    {
                        result.Code = "3";
                        result.Message = "Failed to end ringing call";
                        return result;
                    }
                    result.Success = true;
                    return result;
                }

                var success = await modemManager.EndActiveCallAsync();
                if (!success)
                {
                    result.Code = "4";
                    result.Message = "Failed to end call";
                    return result;
                }

                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                result.Code = "-1";
                result.Message = "Error ending call";
                return result;
            }
        }

        public async Task<FunctionReturnResult> CancelUssdSession(string imei)
        {
            var result = new FunctionReturnResult();

            try
            {
                var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(imei);
                if (modemInfo == null || modemManager == null)
                {
                    result.Code = "1";
                    result.Message = "Modem not found or not connected/managed";
                    return result;
                }

                if (!modemManager.IsUssdSessionActive)
                {
                    result.Code = "2";
                    result.Message = "Modem is not in a USSD session";
                    return result;
                }

                var success = await modemManager.CancelUssdSessionAsync();
                if (!success)
                {
                    result.Code = "3";
                    result.Message = "Failed to cancel USSD session";
                    return result;
                }

                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                result.Code = "4";
                result.Message = "Error canceling USSD session";
                return result;
            }
        }

        public async Task<FunctionReturnResult> SaveModemConfiguration(ModemData modemData, ModemConfigurationSaveModel model)
        {
            var result = new FunctionReturnResult();

            if (string.IsNullOrWhiteSpace(model.FriendlyName))
            {
                result.Code = "SaveModemConfiguration:1";
                result.Message = "Please provide a friendly name";
                return result;
            }

            if (modemData.AssignedPhoneNumberId != model.AssignedPhoneNumberId)
            {
                if (!string.IsNullOrWhiteSpace(modemData.AssignedPhoneNumberId))
                {
                    await _phoneNumberManager.UpdatePhoneNumberModem(modemData.AssignedPhoneNumberId, null);
                }
                
                if (!string.IsNullOrWhiteSpace(model.AssignedPhoneNumberId))
                {
                    PhoneNumberData phoneNumberData = await _phoneNumberManager.GetPhoneNumberData(model.AssignedPhoneNumberId);
                    if (phoneNumberData == null)
                    {
                        result.Code = "SaveModemConfiguration:2";
                        result.Message = "Phone number not found with id";
                        return result;
                    }

                    if (!string.IsNullOrWhiteSpace(phoneNumberData.ModemIMEI))
                    {
                        result.Code = "SaveModemConfiguration:3";
                        result.Message = "Phone number is already assigned to another modem";
                        return result;
                    }

                    await _phoneNumberManager.UpdatePhoneNumberModem(model.AssignedPhoneNumberId, modemData.IMEI);
                }
            }

            var updateDefinition = Builders<ModemData>.Update
                .Set(d => d.AssignedPhoneNumberId, model.AssignedPhoneNumberId)
                .Set(d => d.IsEnabled, model.IsEnabled)
                .Set(d => d.FriendlyName, model.FriendlyName);

            var updateResult = await _modemRepository.UpdateModemByDefinition(modemData.IMEI, updateDefinition);
            if (!updateResult)
            {
                result.Code = "SaveModemConfiguration:4";
                result.Message = "Failed to update modem configuration";
                return result;
            }

            result.Success = true;
            return result;
        }
    }
}
