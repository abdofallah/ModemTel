using MTCore.Entities.Helpers;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Events;
using MTCore.Entities.Phone.Call;
using MTCore.Models.Phone.Call;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Audio;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Managers.Recordings;
using MTInfrastructure.Managers.Webhook;
using MTInfrastructure.Repositories.Phone;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using System.Security.Cryptography;
using System.Net.WebSockets;
using MTInfrastructure.Managers.ModemTelML;
using MTCore.Entities.PhoneNumber;
using MTCore.Interfaces.Modem;
using MTInfrastructure.Plans;

namespace MTInfrastructure.Managers.Phone
{
    public class CallManager
    {
        private readonly CallSessionRepository _callSessionRepository;
        private readonly PhoneNumberManager _phoneNumberManager;
        private readonly ModemPortsManager _modemPortsManager;
        private readonly WebhookManager _webhookManager;
        private readonly ModemTelMLExecutorService _mlExecutorService;
        private readonly ILogger<CallManager> _logger;

        private readonly ClientStreamConnectorService _clientStreamConnectorService;
        private readonly PlanManager _planManager;
        private readonly BalanceCheckGate _balanceCheckGate;
        private readonly CallAudioManager _callAudioManager;
        private readonly RecordingManager _recordingManager;

        private readonly CallEventSubscriptions _subscriptions = new CallEventSubscriptions();

        public CallManager(
            CallSessionRepository callSessionRepository,
            PhoneNumberManager phoneNumberManager,
            ModemPortsManager modemPortsManager,
            WebhookManager webhookManager,
            ModemTelMLExecutorService mlExecutorService,
            IConfiguration configuration,
            ILogger<CallManager> logger,
            ClientStreamConnectorService clientStreamConnectorService,
            PlanManager planManager,
            BalanceCheckGate balanceCheckGate,
            CallAudioManager callAudioManager,
            RecordingManager recordingManager
        )
        {
            _callSessionRepository = callSessionRepository;
            _phoneNumberManager = phoneNumberManager;
            _modemPortsManager = modemPortsManager;
            _webhookManager = webhookManager;
            _mlExecutorService = mlExecutorService;
            _logger = logger;
            _clientStreamConnectorService = clientStreamConnectorService;
            _planManager = planManager;
            _balanceCheckGate = balanceCheckGate;
            _callAudioManager = callAudioManager;
            _recordingManager = recordingManager;
        }

        public async Task<FunctionReturnResult<CallResponseModel>> InitiateCall(CallInitiateModel model)
        {
            var result = new FunctionReturnResult<CallResponseModel>();
            string? usedModemImei = null;

            try
            {
                // Validate phone number id
                if (string.IsNullOrWhiteSpace(model.PhoneNumberId))
                {
                    result.Code = "InitiateCall:1";
                    result.Message = "Phone number ID is required";
                    return result;
                }

                // Validate destination number
                if (string.IsNullOrWhiteSpace(model.To))
                {
                    result.Code = "InitiateCall:2";
                    result.Message = "Destination number is required";
                    return result;
                }

                // Get phone number from database
                var phoneNumber = await _phoneNumberManager.GetPhoneNumberData(model.PhoneNumberId);
                if (phoneNumber == null)
                {
                    result.Code = "InitiateCall:3";
                    result.Message = "Phone number not found";
                    return result;
                }

                // Check if phone number is active
                if (!phoneNumber.IsActive)
                {
                    result.Code = "InitiateCall:4";
                    result.Message = "Phone number is not active";
                    return result;
                }

                // Check if phone number can make calls
                if (!phoneNumber.CanMakeCalls)
                {
                    result.Code = "InitiateCall:5";
                    result.Message = "Phone number is not authorized to make calls";
                    return result;
                }

                if (string.IsNullOrWhiteSpace(phoneNumber.ModemIMEI))
                {
                    result.Code = "InitiateCall:6";
                    result.Message = "Phone number is not assigned to a modem";
                    return result;
                }

                // Get the modem for this phone number
                var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(phoneNumber.ModemIMEI);
                if (modemInfo == null || modemManager == null)
                {
                    result.Code = "InitiateCall:7";
                    result.Message = "Modem not found or not connected/managed";
                    return result;
                }

                // Check if modem is ready
                if (modemManager.State != ModemStateEnum.Ready)
                {
                    result.Code = "InitiateCall:8";
                    result.Message = "Modem is not in ready state";
                    return result;
                }

                // Check if modem is already in a call
                if (modemManager.IsInCall)
                {
                    result.Code = "InitiateCall:9";
                    result.Message = "Modem is already in a call";
                    return result;
                }

                bool isEmergency = PlanDestination.IsEmergencyNumber(model.To, PlanDestination.GetHomeCountry(phoneNumber.CountryCode));
                if (!await _balanceCheckGate.EnterUse(phoneNumber.ModemIMEI, isEmergency))
                {
                    result.Code = PlanCodes.ModemBusy;
                    result.Message = "The modem is checking the balance on 2G. Try again in a minute";
                    return result;
                }
                usedModemImei = phoneNumber.ModemIMEI;

                // Create call session record
                var callSession = new CallSessionData
                {
                    PhoneNumberId = model.PhoneNumberId,
                    ModemIMEI = phoneNumber.ModemIMEI,
                    From = PhoneNumberFormatter.ToE164(phoneNumber.CountryCode, phoneNumber.Number),
                    To = model.To,
                    Direction = CallDirectionEnum.Outbound,
                    Status = CallStatusEnum.Queued,
                    StartTime = DateTime.UtcNow,
                    AudioSampleRate = modemManager.AudioSampleRate,
                    ClientStreamUrl = model.StreamUrl,
                    StatusCallbackUrl = model.StatusCallback
                };
                _recordingManager.PrepareCall(callSession, phoneNumber, modemManager);

                var planResult = await _planManager.AllowCall(phoneNumber.Id, callSession.Id, model.To, false);
                if (!planResult.Success)
                {
                    result.Code = planResult.Code;
                    result.Message = planResult.Message;
                    return result;
                }

                // Save to database
                var inserted = await _callSessionRepository.InsertCallSession(callSession);
                if (!inserted)
                {
                    await _planManager.Finish(phoneNumber.Id, callSession.Id, null);
                    result.Code = "InitiateCall:10";
                    result.Message = "Failed to create call session";
                    return result;
                }

                // Initiate call via modem
                var dialResult = await modemManager.MakeCallAsync(model.To);
                if (dialResult == CallStartResultEnum.Canceled)
                {
                    callSession.Status = CallStatusEnum.Canceled;
                    callSession.EndTime = DateTime.UtcNow;
                    bool wasQueued = await _callSessionRepository.UpdateCallSessionInStatus(callSession.Id, new[] { CallStatusEnum.Queued }, Builders<CallSessionData>.Update
                        .Set(c => c.Status, callSession.Status)
                        .Set(c => c.EndTime, callSession.EndTime));
                    if (wasQueued && !string.IsNullOrEmpty(callSession.StatusCallbackUrl)) _webhookManager.SendCallMissedEvent(callSession).FireAndForget(_logger);

                    result.Code = "InitiateCall:12";
                    result.Message = "The call ended before it started ringing";
                    return result;
                }
                if (dialResult != CallStartResultEnum.Started)
                {
                    // Update call status to Failed
                    var updateDef = Builders<CallSessionData>.Update
                        .Set(c => c.Status, CallStatusEnum.Failed)
                        .Set(c => c.EndTime, DateTime.UtcNow);

                    await _callSessionRepository.UpdateCallSessionInStatus(callSession.Id, new[] { CallStatusEnum.Queued }, updateDef);

                    result.Code = "InitiateCall:11";
                    result.Message = "Failed to initiate call via modem";
                    return result;
                }

                // Update call status to Ringing
                var update = Builders<CallSessionData>.Update
                    .Set(c => c.Status, CallStatusEnum.RingingOutgoing);
                if (!await _callSessionRepository.UpdateCallSessionInStatus(callSession.Id, new[] { CallStatusEnum.Queued }, update))
                {
                    result.Code = "InitiateCall:12";
                    result.Message = "The call ended before it started ringing";
                    return result;
                }

                // Start client stream
                if (!string.IsNullOrWhiteSpace(callSession.ClientStreamUrl))
                {
                    OpenOutgoingStream(callSession).FireAndForget(_logger);
                }

                // todo hmmm should this not be sent using webhook manager automatically? but nvm we keep here for now
                // Format response
                var response = new CallResponseModel
                {
                    Id = callSession.Id,
                    PhoneNumberId = callSession.PhoneNumberId,
                    From = callSession.From,
                    To = callSession.To,
                    Direction = callSession.Direction.ToString(),
                    Status = "ringing",
                    StartTime = callSession.StartTime.ToString("o"),
                    AudioSampleRate = callSession.AudioSampleRate
                };

                result.Success = true;
                result.Data = response;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error initiating call");
                result.Code = "InitiateCall:-1";
                result.Message = "Error initiating call";
                return result;
            }
            finally
            {
                if (usedModemImei != null) _balanceCheckGate.LeaveUse(usedModemImei);
            }
        }

        private Task OpenOutgoingStream(CallSessionData callSession)
        {
            const string reason = "The stream could not be opened, so the call was ended.";
            return new OutgoingStreamGuard
            {
                OpenStream = async () => !await _recordingManager.WaitForAnnouncement(callSession) || await _clientStreamConnectorService.StartStreamAsync(callSession),
                LoadCall = async () => await _callSessionRepository.GetCallSessionById(callSession.Id),
                MarkFailed = call => _callSessionRepository.UpdateCallSessionInStatus(call.Id, CallSessionRepository.ActiveStatuses, Builders<CallSessionData>.Update
                    .Set(c => c.Status, call.Status)
                    .Set(c => c.EndTime, call.EndTime)
                    .Set(c => c.DurationSeconds, call.DurationSeconds)
                    .Push(c => c.Logs, reason)),
                HangUp = () => HangUpModem(callSession.ModemIMEI, callSession.Id),
                Notify = call => string.IsNullOrEmpty(call.StatusCallbackUrl) ? Task.CompletedTask : _webhookManager.SendCallFailedEvent(call, "STREAM_FAILED", reason)
            }.Run(CallSessionRepository.ActiveStatuses);
        }

        private async Task HangUpModem(string modemImei, string callId)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var (_, modemManager) = _modemPortsManager.GetModemByIMEI(modemImei);
                if (modemManager == null) return;
                if (modemManager.IsInCall ? await modemManager.EndActiveCallAsync() : await modemManager.EndRingingCallsAsync()) return;
                await Task.Delay(500);
            }
            _logger.LogWarning($"Call {callId}: the modem could not hang up.");
        }

        public async Task EndCallByPlan(string callId, string code)
        {
            var update = Builders<CallSessionData>.Update
                .Set(c => c.PlanCode, code)
                .AddToSet(c => c.Logs, $"Ended by the SIM plan: {PlanView.GetRefusal(code)}.");
            if (!await _callSessionRepository.UpdateCallSessionInStatus(callId, new[] { CallStatusEnum.CallInProgress }, update)) return;

            var endResult = await EndCall(callId);
            if (!endResult.Success && endResult.Code != "EndCall:2")
            {
                _logger.LogWarning($"Call {callId}: the plan could not end the call ({endResult.Code}).");
            }
        }

        public async Task<FunctionReturnResult<CursorPage<CallResponseModel>>> GetCalls(IReadOnlyCollection<string>? allowedNumberIds, string? phoneNumberId = null, string[]? status = null, int limit = 100, string? since = null, string? cursor = null)
        {
            var result = new FunctionReturnResult<CursorPage<CallResponseModel>>();
            var (query, queryCode, queryMessage) = CursorQuery.Create(since, cursor, limit);
            if (query == null)
            {
                result.Code = $"GetCalls:{queryCode}";
                result.Message = queryMessage;
                return result;
            }

            try
            {
                // Parse status if provided
                List<CallStatusEnum> statusEnum = new List<CallStatusEnum>();
                foreach (var s in status ?? Array.Empty<string>())
                {
                    if (!string.IsNullOrWhiteSpace(s) && Enum.TryParse<CallStatusEnum>(s, true, out var parsedStatus))
                    {
                        statusEnum.Add(parsedStatus);
                    }
                    else
                    {
                        result.Code = "GetCalls:INVALID_STATUS";
                        result.Message = $"Invalid status '{s}' provided";
                        return result;
                    }
                }
                

                // Get calls from repository
                var calls = await _callSessionRepository.GetCallSessions(allowedNumberIds, phoneNumberId, statusEnum, query);

                result.Success = true;
                result.Data = query.CreatePage(calls, c => c.StartTime, c => c.Id, MapCallSessionToResponseModel);
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving calls");
                result.Code = "GetCalls:1";
                result.Message = "Error retrieving calls";
                return result;
            }
        }

        public async Task<FunctionReturnResult<CallResponseModel>> GetCallById(string id)
        {
            var result = new FunctionReturnResult<CallResponseModel>();

            try
            {
                var call = await _callSessionRepository.GetCallSessionById(id);
                if (call == null)
                {
                    result.Code = "GetCallById:1";
                    result.Message = "Call not found";
                    return result;
                }

                result.Success = true;
                result.Data = MapCallSessionToResponseModel(call);
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving call");
                result.Code = "GetCallById:2";
                result.Message = "Error retrieving call";
                return result;
            }
        }

        public async Task<FunctionReturnResult<IObservable<byte[]>>> SubscribeToCallAudioById(string callId)
        {
            var result = new FunctionReturnResult<IObservable<byte[]>>();

            var call = await _callSessionRepository.GetCallSessionById(callId);
            if (call == null)
            {
                result.Code = "SubscribeToCallAudioById:1";
                result.Message = "Call not found";
                return result;
            }

            var subscibeResult = SubscribeToCallAudioByData(call);
            if (!subscibeResult.Success)
            {
                result.Code = "SubscribeToCallAudioById:" + subscibeResult.Code;
                result.Message = subscibeResult.Message;
                return result;
            }

            result.Success = true;
            result.Data = subscibeResult.Data;
            return result;
        }

        public FunctionReturnResult<IObservable<byte[]>> SubscribeToCallAudioByData(CallSessionData call)
        {
            var result = new FunctionReturnResult<IObservable<byte[]>>();

            try
            {
                // Check if call is active
                if (!CallSessionRepository.ActiveStatuses.Contains(call.Status))
                {
                    result.Code = "SubscribeToCallAudioByData:2";
                    result.Message = "Call is not active";
                    return result;
                }

                // Get the modem
                var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(call.ModemIMEI);
                if (modemInfo == null || modemManager == null)
                {
                    result.Code = "SubscribeToCallAudioByData:3";
                    result.Message = "Modem not found";
                    return result;
                }

                result.Success = true;
                result.Data = _subscriptions.SubscribeAudio(call.Id, modemManager);
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error subscribing to call audio");
                result.Code = "SubscribeToCallAudioByData:-1";
                result.Message = "Error subscribing to call audio";
                return result;
            }
        }

        public void RemoveCallSubscriptions(string callId)
        {
            _subscriptions.Remove(callId);
        }

        public async Task<FunctionReturnResult<IObservable<string>?>> SubscribeToCallDTMFByData(CallSessionData call)
        {
            var result = new FunctionReturnResult<IObservable<string>?>();

            try
            {
                // Check if call is active
                if (!CallSessionRepository.ActiveStatuses.Contains(call.Status))
                {
                    result.Code = "SubscribeToDTMFByData:2";
                    result.Message = "Call is not active";
                    return result;
                }

                // Get the modem
                var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(call.ModemIMEI);
                if (modemInfo == null || modemManager == null)
                {
                    result.Code = "SubscribeToDTMFByData:3";
                    result.Message = "Modem not found";
                    return result;
                }

                result.Success = true;
                result.Data = _subscriptions.SubscribeDtmf(call.Id, modemManager);
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error subscribing to DTMF");
                result.Code = "SubscribeToDTMFByData:-1";
                result.Message = "Error subscribing to DTMF";
                return result;
            }
        }

        public async Task<FunctionReturnResult> SendAudioToCallWithCallId(string callId, byte[] audioData)
        {
            var result = new FunctionReturnResult();

            // Get call details
            var call = await _callSessionRepository.GetCallSessionById(callId);
            if (call == null)
            {
                result.Code = "SendAudioToCall:1";
                result.Message = "Call not found";
                return result;
            }

            if (call.Status != CallStatusEnum.CallInProgress)
            {
                result.Code = "SendAudioToCall:2";
                result.Message = "Call is not active";
                return result;
            }

            var sendResult = await SendAudioToCallWithModemImei(call.ModemIMEI, audioData);
            if (!sendResult.Success)
            {
                result.Code = "SendAudioToCall:" + sendResult.Code;
                result.Message = sendResult.Message;
                return result;
            }

            result.Success = true;
            return result;
        }

        public async Task<FunctionReturnResult> SendAudioToCallWithModemImei(string modemImei, byte[] audioData)
        {
            var result = new FunctionReturnResult();

            // Get the modem
            var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(modemImei);
            if (modemInfo == null || modemManager == null)
            {
                result.Code = "SendAudioToCallDirectlyToModem:1";
                result.Message = "Modem not found";
                return result;
            }

            if (!modemManager.IsInCall)
            {
                result.Code = "SendAudioToCallDirectlyToModem:2";
                result.Message = "Modem is not in call";
                return result;
            }

            // Send audio data to modem
            var sent = await modemManager.SendAudioDataAsync(audioData);
            if (!sent.Success)
            {
                result.Code = "SendAudioToCallDirectlyToModem:" + sent.Code;
                result.Message = sent.Message;
                return result;
            }

            result.Code = sent.Code;
            result.Success = true;
            return result;
        }

        public async Task<FunctionReturnResult<bool>> AnswerCall(string callId)
        {
            var result = new FunctionReturnResult<bool>();

            try
            {
                var call = await _callSessionRepository.GetCallSessionById(callId);
                if (call == null)
                {
                    result.Code = "AnswerCall:1";
                    result.Message = "Call not found";
                    return result;
                }

                // Verify call is inbound and ringing
                if (call.Direction != CallDirectionEnum.Inbound || call.Status != CallStatusEnum.RingingIncoming)
                {
                    result.Code = "AnswerCall:2";
                    result.Message = "Call cannot be answered (not an incoming call or not ringing)";
                    return result;
                }

                // Get the modem
                var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(call.ModemIMEI);
                if (modemInfo == null || modemManager == null)
                {
                    result.Code = "AnswerCall:3";
                    result.Message = "Modem not found or not connected";
                    return result;
                }

                // Answer the call via modem
                var answer = await _mlExecutorService.AnswerCallAsync(modemManager, call);
                if (answer != CallAnswerResultEnum.Answered)
                {
                    result.Code = "AnswerCall:4";
                    result.Message = answer == CallAnswerResultEnum.Failed ? "The modem could not answer the call, so it was rejected" : "The call ended before it was answered";
                    return result;
                }

                result.Success = true;
                result.Data = true;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error answering call");
                result.Code = "AnswerCall:5";
                result.Message = "Error answering call";
                return result;
            }
        }

        public async Task<FunctionReturnResult<bool>> EndCall(string callId)
        {
            var result = new FunctionReturnResult<bool>();

            try
            {
                var call = await _callSessionRepository.GetCallSessionById(callId);
                if (call == null)
                {
                    result.Code = "EndCall:1";
                    result.Message = "Call not found";
                    return result;
                }

                // Verify call is in progress or ringing
                if (!CallSessionRepository.ActiveStatuses.Contains(call.Status))
                {
                    result.Code = "EndCall:2";
                    result.Message = "Call is not active";
                    return result;
                }

                // Get the modem
                var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(call.ModemIMEI);
                if (modemInfo == null || modemManager == null)
                {
                    result.Code = "EndCall:3";
                    result.Message = "Modem not found or not connected";
                    return result;
                }

                bool wasAnswered = call.Status == CallStatusEnum.CallInProgress;
                bool isEnded = await new CallHangUp
                {
                    LoadCall = async () => await _callSessionRepository.GetCallSessionById(callId),
                    IsInCall = () => modemManager.IsInCall,
                    EndRinging = () => modemManager.EndRingingCallsAsync(true),
                    EndActive = () => modemManager.EndActiveCallAsync(),
                    Store = StoreHangUp,
                    CloseStream = () => _clientStreamConnectorService.CloseStreamAsync(callId, WebSocketCloseStatus.NormalClosure, "Call ended"),
                    NotifyCanceled = c => string.IsNullOrEmpty(c.StatusCallbackUrl) ? Task.CompletedTask : _webhookManager.SendCallMissedEvent(c),
                    NotifyEnded = c => string.IsNullOrEmpty(c.StatusCallbackUrl) ? Task.CompletedTask : _webhookManager.SendCallEndedEvent(c)
                }.Run(call);
                if (!isEnded)
                {
                    result.Code = "EndCall:4";
                    result.Message = wasAnswered ? "Failed to end active call via modem" : "Failed to end ringing calls via modem";
                    return result;
                }

                result.Success = true;
                result.Data = true;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error ending call");
                result.Code = "EndCall:5";
                result.Message = "Error ending call";
                return result;
            }
        }

        private Task<bool> StoreHangUp(CallSessionData call, IReadOnlyCollection<CallStatusEnum> currentStatuses)
        {
            var update = Builders<CallSessionData>.Update
                .Set(c => c.Status, call.Status)
                .Set(c => c.EndTime, call.EndTime);
            if (call.DurationSeconds.HasValue) update = update.Set(c => c.DurationSeconds, call.DurationSeconds);
            return _callSessionRepository.UpdateCallSessionInStatus(call.Id, currentStatuses, update);
        }

        private async Task<bool> FinishCallSession(string callId, UpdateDefinition<CallSessionData> update, WebSocketCloseStatus closeStatus, string reason)
        {
            if (!await _callSessionRepository.UpdateCallSessionInStatus(callId, CallSessionRepository.ActiveStatuses, update)) return false;

            await _clientStreamConnectorService.CloseStreamAsync(callId, closeStatus, reason);
            return true;
        }

        public async Task EndCallAfterStreamClosed(string callId)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var call = await _callSessionRepository.GetCallSessionById(callId);
                if (call == null || !CallSessionRepository.ActiveStatuses.Contains(call.Status)) return;

                if (call.Status == CallStatusEnum.CallInProgress)
                {
                    var (_, modemManager) = _modemPortsManager.GetModemByIMEI(call.ModemIMEI);
                    if (modemManager == null || !modemManager.IsInCall) return;

                    var endResult = await EndCall(callId);
                    if (!endResult.Success && endResult.Code != "EndCall:2")
                    {
                        _logger.LogWarning($"Call {callId}: could not hang up after the stream closed ({endResult.Code}).");
                    }
                    return;
                }

                var cancelResult = await CancelRingingCall(call.ModemIMEI, false);
                if (cancelResult.Success) return;
                if (cancelResult.Code != "NO_RINGING_CALL")
                {
                    _logger.LogWarning($"Call {callId}: could not cancel after the stream closed ({cancelResult.Code}).");
                    return;
                }

                await Task.Delay(500);
            }
        }

        public async Task<FunctionReturnResult> CancelRingingCall(string modemImei, bool incomingOnly)
        {
            var result = new FunctionReturnResult();

            try
            {
                var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(modemImei);
                if (modemInfo == null || modemManager == null)
                {
                    result.Code = "NOT_CONNECTED";
                    result.Message = "Modem not found or not connected";
                    return result;
                }

                var ringingStatuses = new List<CallStatusEnum> { CallStatusEnum.RingingIncoming };
                if (!incomingOnly) ringingStatuses.AddRange(new[] { CallStatusEnum.Queued, CallStatusEnum.RingingOutgoing });

                var call = await _callSessionRepository.GetCallSessionByStatusesAndModemImei(modemImei, ringingStatuses);
                if (modemManager.IsInCall || (call == null && modemManager.RingingIncomingCall == null))
                {
                    result.Code = "NO_RINGING_CALL";
                    result.Message = incomingOnly ? "No incoming call is ringing on this modem" : "No call is ringing on this modem";
                    return result;
                }

                if (!await modemManager.EndRingingCallsAsync())
                {
                    result.Code = "FAILED";
                    result.Message = "The modem could not end the ringing call";
                    return result;
                }

                if (call != null)
                {
                    call.Status = CallStatusEnum.Canceled;
                    call.EndTime = DateTime.UtcNow;
                    var update = Builders<CallSessionData>.Update
                        .Set(c => c.Status, call.Status)
                        .Set(c => c.EndTime, call.EndTime);

                    bool wasRinging = await _callSessionRepository.UpdateCallSessionInStatus(call.Id, ringingStatuses, update);
                    if (!wasRinging)
                    {
                        await _callSessionRepository.UpdateCallSessionInStatus(call.Id, new[] { CallStatusEnum.MissedCallIncoming, CallStatusEnum.BusyOutgoing, CallStatusEnum.NoAnswerOutgoing }, update);
                    }

                    await _clientStreamConnectorService.CloseStreamAsync(call.Id, WebSocketCloseStatus.NormalClosure, "Call canceled");
                    if (wasRinging && !string.IsNullOrEmpty(call.StatusCallbackUrl))
                    {
                        _webhookManager.SendCallMissedEvent(call).FireAndForget(_logger);
                    }
                }

                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error canceling ringing call");
                result.Code = "FAILED";
                result.Message = "Error canceling the ringing call";
                return result;
            }
        }

        public async Task<FunctionReturnResult<bool>> SendDtmf(string modemImei, string digits)
        {
            var result = new FunctionReturnResult<bool>();

            try
            {
                // Get the modem
                var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(modemImei);
                if (modemInfo == null || modemManager == null)
                {
                    result.Code = "SendDtmf:1";
                    result.Message = "Modem not found or not connected";
                    return result;
                }

                if (!modemManager.IsInCall)
                {
                    result.Code = "SendDtmf:2";
                    result.Message = "Modem is not in call";
                    return result;
                }

                // Send DTMF via modem
                var sent = await modemManager.SendDtmfAsync(digits);
                if (!sent)
                {
                    result.Code = "SendDtmf:3";
                    result.Message = "Failed to send DTMF via modem";
                    return result;
                }

                result.Success = true;
                result.Data = true;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending DTMF");
                result.Code = "SendDtmf:EXCEPTION";
                result.Message = "Error sending DTMF";
                return result;
            }
        }

        public async Task<FunctionReturnResult> ClearBufferedAudio(string modemImei)
        {
            var result = new FunctionReturnResult();

            try
            {
                // Get the modem
                var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(modemImei);
                if (modemInfo == null || modemManager == null)
                {
                    result.Code = "ClearBufferedAudio:1";
                    result.Message = "Modem not found or not connected";
                    return result;
                }

                if (!modemManager.IsInCall)
                {
                    result.Code = "ClearBufferedAudio:2";
                    result.Message = "Modem is not in call";
                    return result;
                }

                // Clear buffered audio via modem
                var cleared = await modemManager.ClearBufferedAudioAsync();
                if (!cleared)
                {
                    result.Code = "ClearBufferedAudio:3";
                    result.Message = "Failed to clear buffered audio via modem";
                    return result;
                }

                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error clearing buffered audio");
                result.Code = "ClearBufferedAudio:EXCEPTION";
                result.Message = "Error clearing buffered audio";
                return result;
            }
        }

        public async Task<FunctionReturnResult> MuteCall(string callId, bool mute)
        {
            var result = new FunctionReturnResult();

            try
            {
                // Get call details
                var call = await _callSessionRepository.GetCallSessionById(callId);
                if (call == null)
                {
                    result.Code = "MuteCall:1";
                    result.Message = "Call not found";
                    return result;
                }

                // Check if call is active
                if (call.Status != CallStatusEnum.CallInProgress)
                {
                    result.Code = "MuteCall:2";
                    result.Message = "Call is not active";
                    return result;
                }

                // Get the modem
                var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(call.ModemIMEI);
                if (modemInfo == null || modemManager == null)
                {
                    result.Code = "MuteCall:3";
                    result.Message = "Modem not found";
                    return result;
                }

                // Set audio volume to 0 (mute) or 90 (unmute)
                int volume = mute ? 0 : 90;
                var success = await modemManager.SetAudioVolumeAsync(volume);
                if (!success)
                {
                    result.Code = "MuteCall:4";
                    result.Message = "Failed to mute/unmute call";
                    return result;
                }

                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error muting/unmuting call");
                result.Code = "MuteCall:5";
                result.Message = "Error muting/unmuting call";
                return result;
            }
        }
        
        public async Task HandleIncomingCall(string modemImei, PhoneNumberData phoneNumberData, string incomingCallerNumber)
        {
            try
            {
                // Check if there's already an active call for this modem
                var activeCall = await _callSessionRepository.GetActiveCallSessionByModemIMEI(modemImei);
                if (activeCall != null)
                {
                    return;
                }

                // Check if number can receive calls
                if (!phoneNumberData.CanReceiveCalls)
                {
                    return;
                }

                var (_, modemManager) = _modemPortsManager.GetModemByIMEI(modemImei);

                // Create call session record
                var callSession = new CallSessionData
                {
                    AudioSampleRate = modemManager?.AudioSampleRate ?? 8000,
                    PhoneNumberId = phoneNumberData.Id,
                    ModemIMEI = modemImei,
                    From = incomingCallerNumber,
                    To = PhoneNumberFormatter.ToE164(phoneNumberData.CountryCode, phoneNumberData.Number),
                    Direction = CallDirectionEnum.Inbound,
                    Status = CallStatusEnum.RingingIncoming,
                    StartTime = DateTime.UtcNow,
                    StatusCallbackUrl = phoneNumberData.IncomingCallEventWebhookUrl
                };
                _recordingManager.PrepareCall(callSession, phoneNumberData, modemManager);

                // Save to database
                var inserted = await _callSessionRepository.InsertCallSession(callSession);
                if (!inserted)
                {
                    _logger.LogError($"Failed to create call session for incoming call from {incomingCallerNumber}");
                    return;
                }

                var incomingPlanResult = await _planManager.AllowCall(phoneNumberData.Id, callSession.Id, incomingCallerNumber, true);
                if (!incomingPlanResult.Success)
                {
                    await RejectIncomingCall(callSession, modemManager, $"Call rejected by the SIM plan: {incomingPlanResult.Message}.", incomingPlanResult.Code);
                    return;
                }

                // Semd incoming call webhook if webhook url exists
                if (string.IsNullOrEmpty(callSession.StatusCallbackUrl)) return;
                var incomingCallResult = await _webhookManager.SendSimpleCallIncomingEvent(callSession, async () => (await _callSessionRepository.GetCallSessionById(callSession.Id))?.Status == CallStatusEnum.RingingIncoming);
                if (!incomingCallResult.Success)
                {
                    await _callSessionRepository.AddLogToCallSession(callSession.Id, $"[{incomingCallResult.Code}] {incomingCallResult.Message}");

                    await RejectIncomingCall(callSession, modemManager, "Call rejected because the incoming call webhook failed.", null);
                    return;
                }

                // Execute ML
                await _mlExecutorService.ExecuteMLAsync(callSession, incomingCallResult.Data);

                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error handling incoming call from {incomingCallerNumber} to modem {modemImei}");
                return;
            }
        }

        private async Task RejectIncomingCall(CallSessionData callSession, IModemManager? modemManager, string reason, string? planCode)
        {
            var update = Builders<CallSessionData>.Update
                .Set(c => c.Status, CallStatusEnum.Failed)
                .Set(c => c.EndTime, DateTime.UtcNow)
                .Push(c => c.Logs, reason);
            if (planCode != null) update = update.Set(c => c.PlanCode, planCode);
            if (!await _callSessionRepository.UpdateCallSessionInStatus(callSession.Id, new[] { CallStatusEnum.RingingIncoming }, update)) return;

            if (modemManager != null && !await modemManager.EndRingingCallsAsync())
            {
                _logger.LogWarning($"Call {callSession.Id}: could not reject the call.");
            }
            if (planCode != null && !string.IsNullOrEmpty(callSession.StatusCallbackUrl))
            {
                await _webhookManager.SendCallFailedEvent(callSession, planCode, reason);
            }
        }

        public async Task AddLogToActiveCall(string modemImei, string text)
        {
            try
            {
                var call = await _callSessionRepository.GetActiveCallSessionByModemIMEI(modemImei);
                if (call != null) await _callSessionRepository.AddLogToCallSession(call.Id, text);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error writing to the log of the active call of modem {modemImei}");
            }
        }

        public async Task HandleCallAnswered(string modemImei)
        {
            try
            {
                // Get the active call for this modem
                var callSessionData = await _callSessionRepository.GetActiveCallSessionByModemIMEI(modemImei);
                if (callSessionData == null)
                {
                    return;
                }

                _callAudioManager.SetCallId(modemImei, callSessionData.Id);
                callSessionData.Status = CallStatusEnum.CallInProgress;
                callSessionData.AnsweredTime = DateTime.UtcNow;

                // Update call status
                var now = DateTime.UtcNow;
                var update = Builders<CallSessionData>.Update
                    .Set(c => c.Status, callSessionData.Status)
                    .Set(c => c.AnsweredTime, callSessionData.AnsweredTime);

                var unansweredStatuses = new[] { CallStatusEnum.Queued, CallStatusEnum.RingingIncoming, CallStatusEnum.RingingOutgoing };
                if (!await _callSessionRepository.UpdateCallSessionInStatus(callSessionData.Id, unansweredStatuses, update)) return;
                _recordingManager.RecordCall(callSessionData, _modemPortsManager.GetModemByIMEI(modemImei).modemManager).FireAndForget(_logger);
                if (!string.IsNullOrEmpty(callSessionData.StatusCallbackUrl))
                {
                    await _webhookManager.SendCallAnsweredEvent(callSessionData);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error handling call answered for modem {modemImei}");
            }
        }

        public async Task HandleCallEnded(string modemImei)
        {
            try
            {
                // Get the active call for this modem
                var callSessionData = await _callSessionRepository.GetActiveCallSessionByModemIMEI(modemImei);
                if (callSessionData == null)
                {
                    _logger.LogDebug($"Received call ended notification but no active call found for modem {modemImei}");
                    return;
                }

                callSessionData.Status = CallStatusEnum.CallEndedByCaller;
                callSessionData.EndTime = DateTime.UtcNow;

                // Update call status
                var now = DateTime.UtcNow;
                var update = Builders<CallSessionData>.Update
                    .Set(c => c.Status, callSessionData.Status)
                    .Set(c => c.EndTime, callSessionData.EndTime);

                // Calculate duration if call was answered
                if (callSessionData.AnsweredTime.HasValue)
                {
                    callSessionData.DurationSeconds = (int)(now - callSessionData.AnsweredTime.Value).TotalSeconds;
                    update = update.Set(c => c.DurationSeconds, callSessionData.DurationSeconds);
                }

                if (!await FinishCallSession(callSessionData.Id, update, WebSocketCloseStatus.NormalClosure, "Call ended on modem")) return;

                if (!string.IsNullOrEmpty(callSessionData.StatusCallbackUrl))
                {
                    await _webhookManager.SendCallEndedEvent(callSessionData);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error handling call ended for modem {modemImei}");
            }
        }

        public async Task HandleModemDisconnected(string modemImei)
        {
            try
            {
                var callSessionData = await _callSessionRepository.GetActiveCallSessionByModemIMEI(modemImei);
                if (callSessionData == null) return;

                var now = DateTime.UtcNow;
                callSessionData.Status = CallStatusEnum.Failed;
                callSessionData.EndTime = now;

                var update = Builders<CallSessionData>.Update
                    .Set(c => c.Status, callSessionData.Status)
                    .Set(c => c.EndTime, callSessionData.EndTime)
                    .Push(c => c.Logs, "Modem disconnected during the call");

                if (callSessionData.AnsweredTime.HasValue)
                {
                    callSessionData.DurationSeconds = (int)(now - callSessionData.AnsweredTime.Value).TotalSeconds;
                    update = update.Set(c => c.DurationSeconds, callSessionData.DurationSeconds);
                }

                if (!await FinishCallSession(callSessionData.Id, update, WebSocketCloseStatus.EndpointUnavailable, "Modem disconnected")) return;

                if (!string.IsNullOrEmpty(callSessionData.StatusCallbackUrl))
                {
                    await _webhookManager.SendCallEndedEvent(callSessionData);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error handling disconnect of modem {modemImei}");
            }
        }

        public async Task HandleCallMissed(string modemImei, string phoneNumber)
        {
            try
            {
                // Get the active call for this modem
                var callSessionData = await _callSessionRepository.GetCallSessionByStatusesAndModemImei(modemImei, new List<CallStatusEnum> { CallStatusEnum.RingingIncoming, CallStatusEnum.RingingOutgoing });
                if (callSessionData == null)
                {
                    _logger.LogDebug($"Received call missed notification but no incoming ringing call found for modem {modemImei}");
                    return;
                }

                if (callSessionData.Direction == CallDirectionEnum.Outbound)
                {
                    callSessionData.Status = CallStatusEnum.NoAnswerOutgoing;
                }
                else
                {
                    callSessionData.Status = CallStatusEnum.MissedCallIncoming;
                }

                callSessionData.EndTime = DateTime.UtcNow;

                // Update call status
                var update = Builders<CallSessionData>.Update
                    .Set(c => c.Status, callSessionData.Status)
                    .Set(c => c.EndTime, callSessionData.EndTime);

                if (!await FinishCallSession(callSessionData.Id, update, WebSocketCloseStatus.NormalClosure, "Call was not answered")) return;

                // Send webhook notification
                if (!string.IsNullOrEmpty(callSessionData.StatusCallbackUrl))
                {
                    await _webhookManager.SendCallMissedEvent(callSessionData);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error handling call missed for modem {modemImei}");
            }
        }

        public async Task HandleCallBusy(string modemImei, string phoneNumber)
        {
            try
            {
                // Get the active call for this modem
                var callSessionData = await _callSessionRepository.GetCallSessionByStatusesAndModemImei(modemImei, new List<CallStatusEnum>() { CallStatusEnum.RingingIncoming, CallStatusEnum.RingingOutgoing });
                if (callSessionData == null)
                {
                    _logger.LogDebug($"Received call busy notification but no incoming/outgoing ringing call found for modem {modemImei}");
                    return;
                }

                callSessionData.Status = callSessionData.Direction == CallDirectionEnum.Inbound ? CallStatusEnum.MissedCallIncoming : CallStatusEnum.BusyOutgoing;
                callSessionData.EndTime = DateTime.UtcNow;

                // Update call status
                var update = Builders<CallSessionData>.Update
                    .Set(c => c.Status, callSessionData.Status)
                    .Set(c => c.EndTime, callSessionData.EndTime);

                if (!await FinishCallSession(callSessionData.Id, update, WebSocketCloseStatus.NormalClosure, "Call was refused or failed")) return;

                // Send webhook notification
                if (!string.IsNullOrEmpty(callSessionData.StatusCallbackUrl))
                {
                    await _webhookManager.SendCallBusyEvent(callSessionData);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error handling call missed for modem {modemImei}");
            }
        }

        private CallResponseModel MapCallSessionToResponseModel(CallSessionData call)
        {
            var model = new CallResponseModel
            {
                Id = call.Id,
                PhoneNumberId = call.PhoneNumberId,
                From = call.Direction == CallDirectionEnum.Outbound ? PhoneNumberFormatter.NormalizeStored(call.From) : call.From,
                To = call.Direction == CallDirectionEnum.Inbound ? PhoneNumberFormatter.NormalizeStored(call.To) : call.To,
                Direction = call.Direction.ToString(),
                Status = call.Status.ToString(),
                StartTime = call.StartTime.ToString("o"),
                DurationSeconds = call.DurationSeconds,
                AudioSampleRate = call.AudioSampleRate
            };

            if (call.AnsweredTime.HasValue)
            {
                model.AnsweredTime = call.AnsweredTime.Value.ToString("o");
            }

            if (call.EndTime.HasValue)
            {
                model.EndTime = call.EndTime.Value.ToString("o");
            }

            return model;
        }
    }
}
