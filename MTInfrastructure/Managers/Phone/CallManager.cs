using MTCore.Entities.Helpers;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Events;
using MTCore.Entities.Phone.Call;
using MTCore.Models.Phone.Call;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Managers.Webhook;
using MTInfrastructure.Repositories.Phone;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using System.Reactive.Subjects;
using System.Security.Cryptography;

namespace MTInfrastructure.Managers.Phone
{
    public class CallManager
    {
        private readonly CallSessionRepository _callSessionRepository;
        private readonly PhoneNumberManager _phoneNumberManager;
        private readonly ModemPortsManager _modemPortsManager;
        private readonly WebhookManager _webhookManager;
        private readonly ILogger<CallManager> _logger;
        private readonly int _mediaTokenExpiryMinutes;
        private readonly Dictionary<string, List<(Subject<byte[]> Subject, EventHandler<AudioDataEventArgs> Handler)>> _audioSubscriptions;
        private readonly Dictionary<string, List<(Subject<string> Subject, EventHandler<DtmfEventArgs> Handler)>> _dtmfSubscriptions;

        public CallManager(
            CallSessionRepository callSessionRepository,
            PhoneNumberManager phoneNumberManager,
            ModemPortsManager modemPortsManager,
            WebhookManager webhookManager,
            IConfiguration configuration,
            ILogger<CallManager> logger)
        {
            _callSessionRepository = callSessionRepository;
            _phoneNumberManager = phoneNumberManager;
            _modemPortsManager = modemPortsManager;
            _webhookManager = webhookManager;
            _logger = logger;
            _mediaTokenExpiryMinutes = int.Parse(configuration["MediaServer:TokenExpiryMinutes"] ?? "60");

            _audioSubscriptions = new Dictionary<string, List<(Subject<byte[]> Subject, EventHandler<AudioDataEventArgs> Handler)>>();
            _dtmfSubscriptions = new Dictionary<string, List<(Subject<string> Subject, EventHandler<DtmfEventArgs> Handler)>>();
        }

        public async Task<FunctionReturnResult<CallResponseModel>> InitiateCall(string apiKeyId, CallInitiateModel model)
        {
            var result = new FunctionReturnResult<CallResponseModel>();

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

                // Create call session record
                var callSession = new CallSessionData
                {
                    PhoneNumberId = model.PhoneNumberId,
                    ModemIMEI = phoneNumber.ModemIMEI,
                    From = $"{phoneNumber.CountryCode}{phoneNumber.Number}",
                    To = model.To,
                    Direction = CallDirectionEnum.Outbound,
                    Status = CallStatusEnum.Queued,
                    StartTime = DateTime.UtcNow,
                    ApiKeyId = apiKeyId
                };

                // Create media session
                (callSession.MediaSessionId, callSession.MediaAuthToken) = GenerateMediaSession(callSession.Id);
                callSession.MediaTokenExpiry = DateTime.UtcNow.AddMinutes(_mediaTokenExpiryMinutes);

                // Save to database
                var inserted = await _callSessionRepository.InsertCallSession(callSession);
                if (!inserted)
                {
                    result.Code = "InitiateCall:10";
                    result.Message = "Failed to create call session";
                    return result;
                }

                // Initiate call via modem
                var dialSuccess = await modemManager.MakeCallAsync(model.To);
                if (!dialSuccess)
                {
                    // Update call status to Failed
                    var updateDef = Builders<CallSessionData>.Update
                        .Set(c => c.Status, CallStatusEnum.Failed)
                        .Set(c => c.EndTime, DateTime.UtcNow);

                    await _callSessionRepository.UpdateCallSession(callSession.Id, updateDef);

                    result.Code = "InitiateCall:11";
                    result.Message = "Failed to initiate call via modem";
                    return result;
                }

                // Update call status to Ringing
                var update = Builders<CallSessionData>.Update
                    .Set(c => c.Status, CallStatusEnum.RingingOutgoing);

                await _callSessionRepository.UpdateCallSession(callSession.Id, update);

                // Format response
                var response = new CallResponseModel
                {
                    Id = callSession.Id,
                    PhoneNumberId = callSession.PhoneNumberId,
                    From = callSession.From,
                    To = callSession.To,
                    Direction = callSession.Direction.ToString(),
                    Status = callSession.Status.ToString(),
                    StartTime = callSession.StartTime.ToString("o"),
                    MediaSession = new MediaSessionModel
                    {
                        Id = callSession.MediaSessionId,
                        Token = callSession.MediaAuthToken
                    }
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
        }

        public async Task<FunctionReturnResult<List<CallResponseModel>>> GetCalls(string? phoneNumberId = null, string? status = null, int limit = 100)
        {
            var result = new FunctionReturnResult<List<CallResponseModel>>();

            try
            {
                // Parse status if provided
                CallStatusEnum? statusEnum = null;
                if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<CallStatusEnum>(status, true, out var parsedStatus))
                {
                    statusEnum = parsedStatus;
                }

                // Get calls from repository
                var calls = await _callSessionRepository.GetCallSessions(phoneNumberId, statusEnum, limit);
                var response = new List<CallResponseModel>();

                foreach (var call in calls)
                {
                    response.Add(MapCallSessionToResponseModel(call));
                }

                result.Success = true;
                result.Data = response;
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

        public async Task<FunctionReturnResult<CallSessionData?>> ValidateMediaToken(string callId, string token)
        {
            var result = new FunctionReturnResult<CallSessionData?>();

            try
            {
                // Get call details
                var call = await _callSessionRepository.GetCallSessionById(callId);
                if (call == null)
                {
                    result.Code = "ValidateMediaToken:1";
                    result.Message = "Call not found";
                    return result;
                }

                // Verify token
                if (call.MediaAuthToken != token)
                {
                    result.Code = "ValidateMediaToken:3";
                    result.Message = "Invalid token";
                    return result;
                }

                // Check if token is expired
                if (call.MediaTokenExpiry.HasValue && call.MediaTokenExpiry.Value < DateTime.UtcNow)
                {
                    result.Code = "ValidateMediaToken:4";
                    result.Message = "Token has expired";
                    return result;
                }

                result.Data = call;
                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error validating media token");
                result.Code = "ValidateMediaToken:-1";
                result.Message = "Error validating media token";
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

            var subscibeResult = await SubscribeToCallAudioById(callId);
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
                if (call.Status != CallStatusEnum.CallInProgress && call.Status != CallStatusEnum.RingingOutgoing && call.Status != CallStatusEnum.RingingIncoming)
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

                // Create observable wrapper for audio events
                var audioStream = new System.Reactive.Subjects.Subject<byte[]>();

                // Store the subscription in a dictionary to be able to unsubscribe later
                if (!_audioSubscriptions.TryGetValue(call.Id, out var subscriptions))
                {
                    subscriptions = new List<(System.Reactive.Subjects.Subject<byte[]> Subject, EventHandler<AudioDataEventArgs> Handler)>();
                    _audioSubscriptions[call.Id] = subscriptions;
                }

                // Create the handler
                EventHandler<AudioDataEventArgs> audioHandler = (sender, args) =>
                {
                    audioStream.OnNext(args.Data);
                };

                // Subscribe to the modem's audio events
                modemManager.OnAudioDataReceived += audioHandler;

                // Store the subscription
                subscriptions.Add((audioStream, audioHandler));

                result.Success = true;
                result.Data = audioStream;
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

        public async Task<FunctionReturnResult> UnsubscribeFromCallAudio(string callId)
        {
            var result = new FunctionReturnResult();

            try
            {
                // Check if we have subscriptions for this call
                if (!_audioSubscriptions.TryGetValue(callId, out var subscriptions))
                {
                    result.Success = true;
                    return result;
                }

                // Get call details
                var call = await _callSessionRepository.GetCallSessionById(callId);
                if (call != null)
                {
                    // Get the modem
                    var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(call.ModemIMEI);
                    if (modemInfo != null && modemManager != null)
                    {
                        // Unsubscribe all handlers
                        foreach (var sub in subscriptions)
                        {
                            modemManager.OnAudioDataReceived -= sub.Handler;
                            sub.Subject.OnCompleted();
                        }
                    }
                    else
                    {
                        // Modem gone, just clean up local subs
                        foreach (var sub in subscriptions)
                        {
                            sub.Subject.OnCompleted();
                        }
                    }
                }
                else
                {
                    // Call gone, just clean up local subs
                    foreach (var sub in subscriptions)
                    {
                        sub.Subject.OnCompleted();
                    }
                }

                // Remove from dictionary
                _audioSubscriptions.Remove(callId);

                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error unsubscribing from call audio");
                result.Code = "UnsubscribeFromCallAudio:1";
                result.Message = "Error unsubscribing from call audio";
                return result;
            }
        }

        public async Task<FunctionReturnResult<IObservable<string>?>> SubscribeToCallDTMFByData(CallSessionData call)
        {
            var result = new FunctionReturnResult<IObservable<string>?>();

            try
            {
                // Check if call is active
                if (call.Status != CallStatusEnum.CallInProgress && call.Status != CallStatusEnum.RingingOutgoing && call.Status != CallStatusEnum.RingingIncoming)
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

                // Create observable wrapper for DTMF events
                var dtmfStream = new System.Reactive.Subjects.Subject<string>();

                // Store the subscription in a dictionary to be able to unsubscribe later
                if (!_dtmfSubscriptions.TryGetValue(call.Id, out var subscriptions))
                {
                    subscriptions = new List<(System.Reactive.Subjects.Subject<string> Subject, EventHandler<DtmfEventArgs> Handler)>();
                    _dtmfSubscriptions[call.Id] = subscriptions;
                }

                // Create the handler
                EventHandler<DtmfEventArgs> dtmfHandler = (sender, args) =>
                {
                    dtmfStream.OnNext(args.Digit);
                };

                // Subscribe to the modem's DTMF events
                modemManager.OnDtmfReceived += dtmfHandler;

                // Store the subscription
                subscriptions.Add((dtmfStream, dtmfHandler));

                result.Success = true;
                result.Data = dtmfStream;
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
                var answered = await modemManager.AnswerCallAsync();
                if (!answered)
                {
                    result.Code = "AnswerCall:4";
                    result.Message = "Failed to answer call via modem";
                    return result;
                }

                // Update call status
                var now = DateTime.UtcNow;
                var update = Builders<CallSessionData>.Update
                    .Set(c => c.Status, CallStatusEnum.CallInProgress)
                    .Set(c => c.AnsweredTime, now);

                await _callSessionRepository.UpdateCallSession(call.Id, update);

                // Send webhook notification
                await _webhookManager.SendCallAnsweredEvent(call.PhoneNumberId, call.Id, call.From, call.To);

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
                if (call.Status != CallStatusEnum.CallInProgress && call.Status != CallStatusEnum.RingingIncoming && call.Status != CallStatusEnum.RingingOutgoing)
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

                // End the call via modem
                var ended = false;
                if (call.Status == CallStatusEnum.CallInProgress)
                {
                    ended = await modemManager.EndActiveCallAsync();
                    if (!ended)
                    {
                        result.Code = "EndCall:4";
                        result.Message = "Failed to end active call via modem";
                        return result;
                    }
                }
                else if (call.Status == CallStatusEnum.RingingIncoming || call.Status == CallStatusEnum.RingingOutgoing)
                {
                    ended = await modemManager.EndRingingCallsAsync();
                    if (!ended)
                    {
                        result.Code = "EndCall:4";
                        result.Message = "Failed to end ringing calls via modem";
                        return result;
                    }
                }

                // Update call status
                var now = DateTime.UtcNow;
                var update = Builders<CallSessionData>.Update
                    .Set(c => c.Status, CallStatusEnum.CallEndedByCallee)
                    .Set(c => c.EndTime, now);

                // Calculate duration if call was answered
                if (call.AnsweredTime.HasValue)
                {
                    var duration = (int)(now - call.AnsweredTime.Value).TotalSeconds;
                    update = update.Set(c => c.DurationSeconds, duration);
                }

                await _callSessionRepository.UpdateCallSession(call.Id, update);

                // Send webhook notification
                // we delay because EndCall is called by the v1/api/hangup function which some users use to end session on their side without waiting for confirmation from webhook
                _ = Task.Run(async () =>
                {
                    await Task.Delay(100);
                    await _webhookManager.SendCallEndedEvent(call.PhoneNumberId, call.Id, call.From, call.To);
                });
                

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

        public async Task<FunctionReturnResult<bool>> SendDtmf(string callId, string digits)
        {
            var result = new FunctionReturnResult<bool>();

            try
            {
                var call = await _callSessionRepository.GetCallSessionById(callId);
                if (call == null)
                {
                    result.Code = "SendDtmf:1";
                    result.Message = "Call not found";
                    return result;
                }

                // Verify call is in progress
                if (call.Status != CallStatusEnum.CallInProgress)
                {
                    result.Code = "SendDtmf:2";
                    result.Message = "Call is not active";
                    return result;
                }

                // Get the modem
                var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(call.ModemIMEI);
                if (modemInfo == null || modemManager == null)
                {
                    result.Code = "SendDtmf:3";
                    result.Message = "Modem not found or not connected";
                    return result;
                }

                // Send DTMF via modem
                var sent = await modemManager.SendDtmfAsync(digits);
                if (!sent)
                {
                    result.Code = "SendDtmf:4";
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
                result.Code = "SendDtmf:5";
                result.Message = "Error sending DTMF";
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

        public async Task<FunctionReturnResult<MediaSessionModel>> GetMediaSession(string callId)
        {
            var result = new FunctionReturnResult<MediaSessionModel>();

            try
            {
                var call = await _callSessionRepository.GetCallSessionById(callId);
                if (call == null)
                {
                    result.Code = "GetMediaSession:1";
                    result.Message = "Call not found";
                    return result;
                }

                // Verify call is active
                if (call.Status != CallStatusEnum.CallInProgress && call.Status != CallStatusEnum.RingingOutgoing && call.Status != CallStatusEnum.RingingIncoming)
                {
                    result.Code = "GetMediaSession:2";
                    result.Message = "Call is not active";
                    return result;
                }

                // Check if token is expired
                if (call.MediaTokenExpiry < DateTime.UtcNow)
                {
                    // Generate new token
                    (call.MediaSessionId, call.MediaAuthToken) = GenerateMediaSession(call.Id);
                    call.MediaTokenExpiry = DateTime.UtcNow.AddMinutes(_mediaTokenExpiryMinutes);

                    // Update call
                    var update = Builders<CallSessionData>.Update
                        .Set(c => c.MediaSessionId, call.MediaSessionId)
                        .Set(c => c.MediaAuthToken, call.MediaAuthToken)
                        .Set(c => c.MediaTokenExpiry, call.MediaTokenExpiry);

                    await _callSessionRepository.UpdateCallSession(call.Id, update);
                }

                var mediaSession = new MediaSessionModel
                {
                    Id = call.MediaSessionId,
                    Token = call.MediaAuthToken
                };

                result.Success = true;
                result.Data = mediaSession;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting media session");
                result.Code = "GetMediaSession:3";
                result.Message = "Error getting media session";
                return result;
            }
        }

        public async Task<string?> HandleIncomingCall(string modemImei, string phoneNumber)
        {
            try
            {
                // Check if there's already an active call for this modem
                var activeCall = await _callSessionRepository.GetActiveCallSessionByModemIMEI(modemImei);
                if (activeCall != null)
                {
                    _logger.LogWarning($"Received incoming call notification but modem {modemImei} already has an active call");
                    return null;
                }

                // Get the phone number associated with this modem
                var phoneNumberData = await _phoneNumberManager.GetPhoneNumberByModemIMEI(modemImei);
                if (phoneNumberData == null)
                {
                    _logger.LogWarning($"Received incoming call but no phone number is associated with modem {modemImei}");
                    return null;
                }

                // Create call session record
                var callSession = new CallSessionData
                {
                    PhoneNumberId = phoneNumberData.Id,
                    ModemIMEI = modemImei,
                    From = phoneNumber,
                    To = $"{phoneNumberData.CountryCode}{phoneNumberData.Number}",
                    Direction = CallDirectionEnum.Inbound,
                    Status = CallStatusEnum.RingingIncoming,
                    StartTime = DateTime.UtcNow
                };

                // Create media session
                (callSession.MediaSessionId, callSession.MediaAuthToken) = GenerateMediaSession(callSession.Id);
                callSession.MediaTokenExpiry = DateTime.UtcNow.AddMinutes(_mediaTokenExpiryMinutes);

                // Save to database
                var inserted = await _callSessionRepository.InsertCallSession(callSession);
                if (!inserted)
                {
                    _logger.LogError($"Failed to create call session for incoming call from {phoneNumber}");
                    return null;
                }

                // Send webhook notification
                await _webhookManager.SendCallIncomingEvent(
                    phoneNumberData.Id,
                    callSession.Id,
                    phoneNumber,
                    $"{phoneNumberData.CountryCode}{phoneNumberData.Number}",
                    callSession.MediaAuthToken);

                _logger.LogInformation($"Processed incoming call from {phoneNumber} to modem {modemImei}");

                return callSession.Id;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error handling incoming call from {phoneNumber} to modem {modemImei}");
            }

            return null;
        }

        public async Task HandleCallAnswered(string modemImei)
        {
            try
            {
                // Get the active call for this modem
                var call = await _callSessionRepository.GetActiveCallSessionByModemIMEI(modemImei);
                if (call == null)
                {
                    _logger.LogWarning($"Received call answered notification but no active call found for modem {modemImei}");
                    return;
                }

                // Update call status
                var now = DateTime.UtcNow;
                var update = Builders<CallSessionData>.Update
                    .Set(c => c.Status, CallStatusEnum.CallInProgress)
                    .Set(c => c.AnsweredTime, now);

                await _callSessionRepository.UpdateCallSession(call.Id, update);

                // Send webhook notification for inbound calls only (outbound calls are answered by the API client)
                if (call.Direction == CallDirectionEnum.Inbound)
                {
                    await _webhookManager.SendCallAnsweredEvent(call.PhoneNumberId, call.Id, call.From, call.To);
                }

                _logger.LogInformation($"Processed call answered event for modem {modemImei}");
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
                var call = await _callSessionRepository.GetActiveCallSessionByModemIMEI(modemImei);
                if (call == null)
                {
                    _logger.LogWarning($"Received call ended notification but no active call found for modem {modemImei}");
                    return;
                }

                // Update call status
                var now = DateTime.UtcNow;
                var update = Builders<CallSessionData>.Update
                    .Set(c => c.Status, CallStatusEnum.CallEndedByCaller)
                    .Set(c => c.EndTime, now);

                // Calculate duration if call was answered
                if (call.AnsweredTime.HasValue)
                {
                    var duration = (int)(now - call.AnsweredTime.Value).TotalSeconds;
                    update = update.Set(c => c.DurationSeconds, duration);
                }

                await _callSessionRepository.UpdateCallSession(call.Id, update);

                // Send webhook notification
                await _webhookManager.SendCallEndedEvent(call.PhoneNumberId, call.Id, call.From, call.To);

                _logger.LogInformation($"Processed call ended event for modem {modemImei}");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error handling call ended for modem {modemImei}");
            }
        }

        public async Task HandleCallMissed(string modemImei, string phoneNumber)
        {
            try
            {
                // Get the active call for this modem
                var call = await _callSessionRepository.GetCallSessionByStatusAndModemImei(modemImei, CallStatusEnum.RingingIncoming);
                if (call == null)
                {
                    _logger.LogWarning($"Received call missed notification but no incoming ringing call found for modem {modemImei}");
                    return;
                }

                // Update call status
                var update = Builders<CallSessionData>.Update
                    .Set(c => c.Status, CallStatusEnum.MissedCallIncoming)
                    .Set(c => c.EndTime, DateTime.UtcNow);

                await _callSessionRepository.UpdateCallSession(call.Id, update);

                // Send webhook notification
                await _webhookManager.SendCallMissedEvent(call.PhoneNumberId, call.Id, call.From, call.To);

                _logger.LogInformation($"Processed call missed event for modem {modemImei}");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error handling call missed for modem {modemImei}");
            }
        }

        private (string sessionId, string authToken) GenerateMediaSession(string callId)
        {
            var sessionId = Guid.NewGuid().ToString();

            // Generate auth token
            var tokenData = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(tokenData);
            }
            var authToken = Convert.ToBase64String(tokenData).Replace("+", "").Replace("/", "").Replace("=", "");

            return (sessionId, authToken);
        }

        private CallResponseModel MapCallSessionToResponseModel(CallSessionData call)
        {
            var model = new CallResponseModel
            {
                Id = call.Id,
                PhoneNumberId = call.PhoneNumberId,
                From = call.From,
                To = call.To,
                Direction = call.Direction.ToString(),
                Status = call.Status.ToString(),
                StartTime = call.StartTime.ToString("o"),
                DurationSeconds = call.DurationSeconds
            };

            if (call.AnsweredTime.HasValue)
            {
                model.AnsweredTime = call.AnsweredTime.Value.ToString("o");
            }

            if (call.EndTime.HasValue)
            {
                model.EndTime = call.EndTime.Value.ToString("o");
            }

            // Only include media session for active calls
            if (call.Status == CallStatusEnum.CallInProgress || call.Status == CallStatusEnum.RingingIncoming || call.Status == CallStatusEnum.RingingOutgoing)
            {
                model.MediaSession = new MediaSessionModel
                {
                    Id = call.MediaSessionId,
                    Token = call.MediaAuthToken
                };
            }

            return model;
        }
    }
}
