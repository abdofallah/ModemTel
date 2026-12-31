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
using MTCore.Entities.Modem.Log;
using MTCore.Interfaces.Modem;
using MTCore.Models.Phone.Call;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Live;
using System.Text.Json;

namespace MTInfrastructure.Managers.Modem
{
    public class ModemManager
    {
        private readonly ModemRepository _modemRepository;
        private readonly ModemLogsRepository _modemLogsRepository;
        private readonly ModemPortsManager _modemPortsManager;
        private readonly PhoneNumberManager _phoneNumberManager;
        private readonly CallSessionRepository _callSessionRepository;

        private readonly CallManager _callManager;
        private readonly LiveEventsManager _liveEventsManager;
        private readonly BalanceCheckGate _balanceCheckGate;
        private readonly NetworkModeSwitcher _networkModeSwitcher;
        private readonly Dictionary<string, string> _publishedModems = new Dictionary<string, string>();

        public ModemManager(
            ModemRepository modemRepository,
            ModemLogsRepository modemLogsRepository,
            ModemPortsManager modemPortsManager,
            PhoneNumberManager phoneNumberManager,
            CallSessionRepository callSessionRepository,
            CallManager callManager,
            LiveEventsManager liveEventsManager,
            BalanceCheckGate balanceCheckGate,
            NetworkModeSwitcher networkModeSwitcher)
        {
            _modemRepository = modemRepository;
            _modemLogsRepository = modemLogsRepository;
            _modemPortsManager = modemPortsManager;
            _phoneNumberManager = phoneNumberManager;
            _callSessionRepository = callSessionRepository;
            _callManager = callManager;
            _liveEventsManager = liveEventsManager;
            _balanceCheckGate = balanceCheckGate;
            _networkModeSwitcher = networkModeSwitcher;

            _modemLogsRepository.OnInserted += log =>
            {
                if (_liveEventsManager.HasLogSubscribers(log.ModemIMEI)) _liveEventsManager.PublishModemLog(log.ModemIMEI, MapLog(log));
            };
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
            var activeCalls = await _callSessionRepository.GetActiveCallSessions();

            List<ModemModel> modemModelList = new List<ModemModel>();
            foreach (var dbModem in databaseModems)
            {
                ModemModel currentModemModel = new ModemModel()
                {
                    IMEI = dbModem.IMEI,
                    AssignedPhoneNumberId = dbModem.AssignedPhoneNumberId,
                    FriendlyName = dbModem.FriendlyName,
                    IsEnabled = dbModem.IsEnabled,
                    LastSeenConnected = dbModem.LastSeenConnected.Year > 1 ? dbModem.LastSeenConnected : null,
                    LastSeenReady = dbModem.LastSeenReady.Year > 1 ? dbModem.LastSeenReady : null,
                    Is2GSwitchEnabled = dbModem.Is2GSwitchEnabled,
                    IsNetworkRestorePending = dbModem.NetworkRestoreMode != null && _networkModeSwitcher.HasRestoreFailed(dbModem.IMEI)
                };

                if (currentDetectedModems.TryGetValue(dbModem.IMEI, out var currentDetectedModem) && currentDetectedModem.modemInfo != null && currentDetectedModem.modemManager != null)
                {
                    currentModemModel.PortId = currentDetectedModem.modemInfo.ParentIdentifier;
                    currentModemModel.Is2GSwitchTested = NetworkModeSwitcher.IsTested(currentDetectedModem.modemManager.ModemType, currentDetectedModem.modemManager.Information.Model);
                    currentModemModel.State = currentDetectedModem.modemManager.State;
                    currentModemModel.SimState = currentDetectedModem.modemManager.SimState;
                    currentModemModel.VoiceHelperState = currentDetectedModem.modemManager.VoiceHelperState;
                    currentModemModel.KeyPresses = currentDetectedModem.modemManager.KeyPresses;
                    currentModemModel.SmsStorage = _modemPortsManager.GetSmsStorage(dbModem.IMEI);
                    currentModemModel.IsSmsFormatRefused = currentDetectedModem.modemManager.IsSmsFormatRefused;
                    currentModemModel.Manufacturer = NullIfEmpty(currentDetectedModem.modemManager.Information.Manufacturer);
                    currentModemModel.Model = NullIfEmpty(currentDetectedModem.modemManager.Information.Model);
                    currentModemModel.Firmware = NullIfEmpty(currentDetectedModem.modemManager.Information.Revision);
                    currentModemModel.CurrentCall = GetCurrentCall(activeCalls.FirstOrDefault(c => c.ModemIMEI == dbModem.IMEI), currentDetectedModem.modemManager);

                    if (currentModemModel.State == ModemStateEnum.Ready)
                    {
                        currentModemModel.OperatorName = currentDetectedModem.modemManager.NetworkOperator;
                        currentModemModel.SignalStrength = currentDetectedModem.modemManager.SignalStrength;
                        currentModemModel.IsInCall = currentDetectedModem.modemManager.IsInCall;
                        currentModemModel.IsUSSDSessionActive = currentDetectedModem.modemManager.IsUssdSessionActive;
                        currentModemModel.IsUSSDReplyExpected = currentDetectedModem.modemManager.IsUssdReplyExpected;
                    }
                }
                else // Modem in DB but not detected/managed
                {
                    currentModemModel.State = ModemStateEnum.Unknown; // Or Initializing? Disconnected seems better
                    currentModemModel.SimState = ModemSimStateEnum.Unknown;
                    currentModemModel.IsInCall = false;
                    currentModemModel.IsUSSDSessionActive = false;
                }

                modemModelList.Add(currentModemModel);
            }

            result.Success = true;
            result.Data = modemModelList;
            return result;
        }

        public async Task<FunctionReturnResult<ModemModel>> GetModem(string imei)
        {
            var result = new FunctionReturnResult<ModemModel>();

            var modem = (await GetModemListAsModel()).Data?.FirstOrDefault(m => m.IMEI == imei);
            if (modem == null)
            {
                result.Code = "GetModem:NOT_FOUND";
                result.Message = "Modem not found";
                return result;
            }

            result.Success = true;
            result.Data = modem;
            return result;
        }

        public async Task PublishModemChanges()
        {
            if (!_liveEventsManager.HasConnections) return;

            foreach (var modem in (await GetModemListAsModel()).Data ?? new List<ModemModel>())
            {
                string state = JsonSerializer.Serialize(modem);
                if (_publishedModems.TryGetValue(modem.IMEI, out var publishedState) && publishedState == state) continue;

                _publishedModems[modem.IMEI] = state;
                _liveEventsManager.Publish("modem.updated", modem);
            }
        }

        private static CurrentCallModel? GetCurrentCall(CallSessionData? call, IModemManager modemManager)
        {
            if (call != null)
            {
                return new CurrentCallModel
                {
                    CallId = call.Id,
                    PhoneNumberId = call.PhoneNumberId,
                    Direction = call.Direction.ToString(),
                    Status = call.Status.ToString(),
                    From = call.From,
                    To = call.To,
                    RemoteNumber = call.Direction == CallDirectionEnum.Inbound ? call.From : call.To,
                    StartTime = call.StartTime,
                    AnsweredTime = call.AnsweredTime,
                    AudioSampleRate = call.AudioSampleRate,
                    ListenState = CallListenManager.GetListenState(call.Status).ToString()
                };
            }

            if (modemManager.RingingIncomingCall is not { } ringing) return null;
            return new CurrentCallModel
            {
                Direction = CallDirectionEnum.Inbound.ToString(),
                Status = CallStatusEnum.RingingIncoming.ToString(),
                From = ringing.Number,
                RemoteNumber = ringing.Number,
                StartTime = ringing.Since,
                AudioSampleRate = modemManager.AudioSampleRate,
                ListenState = CallListenStateEnum.NotAnswered.ToString()
            };
        }

        private static string? NullIfEmpty(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        private static ModemLogModel MapLog(ModemLogData log)
        {
            return new ModemLogModel
            {
                Id = log.Id,
                Type = log.Type.ToString(),
                Message = log.Message,
                Timestamp = log.Timestamp,
                RelatedCommand = log.RelatedCommand,
                IsUserGenerated = log.IsUserGenerated
            };
        }

        public async Task<FunctionReturnResult<ModemLogListModel?>> GetModemLogs(string imei, ModemLogsRequestModel request)
        {
            var result = new FunctionReturnResult<ModemLogListModel?>();

            if (!HistoryFilters.TryParseLogCursor(request.Cursor, out var cursorTimestamp, out var cursorId))
            {
                result.Code = "GetModemLogs:7";
                result.Message = "Invalid cursor";
                return result;
            }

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
                var logs = await _modemLogsRepository.GetModemLogs(imei, request.Since, request.Until, cursorTimestamp, cursorId, request.MaxLogs + 1);
                bool hasMore = logs.Count > request.MaxLogs;
                if (hasMore) logs.RemoveAt(logs.Count - 1);

                result.Success = true;
                result.Data = new ModemLogListModel
                {
                    Items = logs.Select(MapLog).ToList(),
                    NextCursor = hasMore ? HistoryFilters.CreateLogCursor(logs[^1].Timestamp, logs[^1].Id) : null
                };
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

                if (_balanceCheckGate.IsCheckRunning(imei) && (request.Type == "ussd" || AtCommandGuard.ChangesBalanceCheck(request.Command)))
                {
                    result.Code = "8";
                    result.Message = "A balance check is using the modem. Wait for it or cancel it";
                    return result;
                }

                (bool success, List<string>? response) commandResult;

                // Handle command based on type
                if (request.Type == "at")
                {
                    string? blockedReason = AtCommandGuard.GetBlockedReason(request.Command);
                    if (blockedReason != null)
                    {
                        result.Code = "3";
                        result.Message = blockedReason;
                        return result;
                    }

                    var responseTuple = await modemManager.SendCommandAsync(request.Command.Trim(), 5000, true, false, "user");
                    commandResult = (responseTuple.success, responseTuple.response);
                }
                else if (request.Type == "ussd")
                {
                    var ussdCode = request.Command.Trim();
                    if (!modemManager.IsUssdReplyExpected && !UssdMessage.IsValidCode(ussdCode))
                    {
                        result.Code = "4";
                        result.Message = "Invalid USSD code format (should start with * or #)";
                        return result;
                    }
                    if (!UssdMessage.IsValidReply(ussdCode))
                    {
                        result.Code = "4";
                        result.Message = "A USSD answer can have up to 182 plain letters, digits and signs, without quotation marks";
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
                    var cancelResult = await _callManager.CancelRingingCall(imei, false);
                    if (!cancelResult.Success)
                    {
                        result.Code = cancelResult.Code == "NO_RINGING_CALL" ? "2" : "3";
                        result.Message = cancelResult.Code == "NO_RINGING_CALL" ? "Modem is not in an active or ringing call" : "Failed to end ringing call";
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

        public async Task<FunctionReturnResult> RejectModemCall(string imei)
        {
            var result = await _callManager.CancelRingingCall(imei, true);
            if (!result.Success)
            {
                result.Code = "RejectModemCall:" + (result.Code == "NO_RINGING_CALL" ? "NO_INCOMING_CALL" : result.Code);
            }
            return result;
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

                if (_balanceCheckGate.IsCheckRunning(imei))
                {
                    result.Code = "5";
                    result.Message = "This session belongs to a balance check. Cancel the balance check instead";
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

        public async Task<FunctionReturnResult> SaveBalanceCheck(string imei, bool switchTo2G)
        {
            try
            {
                return await _modemRepository.SetSwitchEnabled(imei, switchTo2G)
                    ? new FunctionReturnResult { Success = true }
                    : new FunctionReturnResult { Code = "SaveBalanceCheck:NOT_FOUND", Message = "Modem not found" };
            }
            catch (Exception)
            {
                return new FunctionReturnResult { Code = "SaveBalanceCheck:FAILED", Message = "Could not save the setting" };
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

            string? newPhoneNumberId = NullIfEmpty(model.AssignedPhoneNumberId);
            string? oldPhoneNumberId = NullIfEmpty(modemData.AssignedPhoneNumberId);
            if (oldPhoneNumberId != newPhoneNumberId)
            {
                if (newPhoneNumberId != null)
                {
                    PhoneNumberData phoneNumberData = await _phoneNumberManager.GetPhoneNumberData(newPhoneNumberId);
                    if (phoneNumberData == null)
                    {
                        result.Code = "SaveModemConfiguration:2";
                        result.Message = "Phone number not found with id";
                        return result;
                    }

                    if (!string.IsNullOrWhiteSpace(phoneNumberData.ModemIMEI) && phoneNumberData.ModemIMEI != modemData.IMEI)
                    {
                        result.Code = "SaveModemConfiguration:3";
                        result.Message = "Phone number is already assigned to another modem";
                        return result;
                    }

                    await _phoneNumberManager.UpdatePhoneNumberModem(newPhoneNumberId, modemData.IMEI);
                }

                if (oldPhoneNumberId != null)
                {
                    await _phoneNumberManager.UpdatePhoneNumberModem(oldPhoneNumberId, null);
                }
            }

            var updateDefinition = Builders<ModemData>.Update
                .Set(d => d.AssignedPhoneNumberId, newPhoneNumberId)
                .Set(d => d.IsEnabled, model.IsEnabled)
                .Set(d => d.FriendlyName, model.FriendlyName.Trim());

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
