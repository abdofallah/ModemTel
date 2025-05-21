using Microsoft.Extensions.Logging;
using MTCore.Entities.Modem.Log;
using MTCore.Entities.ModemTelML;
using MTCore.Entities.Phone.Call;
using MTCore.Interfaces.Audio;
using MTCore.Interfaces.Modem;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Managers.Phone;
using MTInfrastructure.Managers.Webhook;
using MTInfrastructure.Repositories.Phone;
using System.Xml.Serialization;

namespace MTInfrastructure.Managers.ModemTelML
{
    public class ModemTelMLExecutorService
    {
        private readonly ILogger<ModemTelMLExecutorService> _logger;
        private readonly ModemPortsManager _modemPortsManager;
        private readonly ClientStreamConnectorService _clientStreamConnectorService;
        private readonly CallSessionRepository _callSessionRepository;
        private readonly ITTSService _ttsService;
        private readonly IAudioPlaybackService _audioPlaybackService;
        private readonly WebhookManager _webhookManager;

        public ModemTelMLExecutorService(
            ILogger<ModemTelMLExecutorService> logger,
            ModemPortsManager modemPortsManager,
            ClientStreamConnectorService clientStreamConnectorService,
            CallSessionRepository callSessionRepository,
            ITTSService ttsService,
            IAudioPlaybackService audioPlaybackService,
            WebhookManager webhookManager
        )
        {
            _logger = logger;
            _modemPortsManager = modemPortsManager;
            _clientStreamConnectorService = clientStreamConnectorService;
            _callSessionRepository = callSessionRepository;
            _ttsService = ttsService;
            _audioPlaybackService = audioPlaybackService;
            _webhookManager = webhookManager;
        }

        public async Task ExecuteMLAsync(CallSessionData callSession, string modemTelMLString)
        {
            Response? modemTelMLResponse = ParseModemTelML(modemTelMLString, callSession.Id);
            if (modemTelMLResponse == null || modemTelMLResponse.Verbs == null || modemTelMLResponse.Verbs.Count == 0)
            {
                _logger.LogWarning($"CallSid {callSession.Id}: ModemTelML was empty or invalid. Rejecting call.");
                await HandleEmptyOrInvalidML(callSession);
                return;
            }

            var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(callSession.ModemIMEI);
            if (modemManager == null)
            {
                _logger.LogError($"CallSid {callSession.Id}: Modem IMEI {callSession.ModemIMEI} not found or manager not available. Cannot execute ML.");
                // Potentially update call to failed here
                return;
            }

            bool callAnsweredByML = false;
            bool connectVerbEncountered = false;

            try
            {
                foreach (var verb in modemTelMLResponse.Verbs)
                {
                    var currentCallState = await _callSessionRepository.GetCallSessionById(callSession.Id);
                    if (currentCallState == null || !IsCallActiveForMLExecution(currentCallState.Status))
                    {
                        _logger.LogInformation($"CallSid {callSession.Id}: Call no longer active ({currentCallState?.Status}). Stopping ML execution.");
                        break;
                    }
                    // Update local callSession with latest DB state, especially status
                    callSession.Status = currentCallState.Status;
                    callSession.AnsweredTime = currentCallState.AnsweredTime;


                    _logger.LogInformation($"CallSid {callSession.Id}: Executing verb: {verb.GetType().Name}");
                    switch (verb)
                    {
                        case Say sayVerb:
                            if (!callAnsweredByML) { callAnsweredByML = await AnswerCallIfNeededAsync(modemManager, callSession); }
                            if (callAnsweredByML) { await ExecuteSayAsync(modemManager, callSession, sayVerb); }
                            else { _logger.LogWarning($"CallSid {callSession.Id}: Call not answered, skipping <Say>."); }
                            break;
                        case Play playVerb:
                            if (!callAnsweredByML) { callAnsweredByML = await AnswerCallIfNeededAsync(modemManager, callSession); }
                            if (callAnsweredByML) { await ExecutePlayAsync(modemManager, callSession, playVerb); }
                            else { _logger.LogWarning($"CallSid {callSession.Id}: Call not answered, skipping <Play>."); }
                            break;
                        case Connect connectVerb:
                            connectVerbEncountered = true; // Mark that <Connect> was seen.
                            if (!callAnsweredByML) { callAnsweredByML = await AnswerCallIfNeededAsync(modemManager, callSession); }
                            if (callAnsweredByML) { await ExecuteConnectAsync(callSession, connectVerb); }
                            else { _logger.LogWarning($"CallSid {callSession.Id}: Call not answered, skipping <Connect>."); }
                            // If Connect fails to establish, the call should likely terminate.
                            // ClientStreamConnectorService should handle this and potentially update call status.
                            // For now, we assume if ExecuteConnectAsync returns, the stream setup is initiated.
                            // The ML execution effectively pauses here, waiting for the stream to end.
                            // The actual "blocking" is handled by ClientStreamConnectorService.
                            // If we want subsequent verbs after Connect (e.g. after stream ends), this loop needs rework.
                            // Twilio's TwiML for <Connect><Stream> often means the rest of the document is ignored unless stream fails early.
                            // For simplicity, let's assume <Connect> is the last effective action for now regarding ML doc.
                            goto EndLoop;
                        case Reject rejectVerb:
                            await ExecuteRejectAsync(modemManager, callSession, rejectVerb, callAnsweredByML);
                            goto EndLoop;
                        case Hangup hangupVerb:
                            await ExecuteHangupAsync(modemManager, callSession, hangupVerb, callAnsweredByML);
                            goto EndLoop;
                        default:
                            _logger.LogWarning($"CallSid {callSession.Id}: Unknown ModemTelML verb: {verb.GetType().Name}");
                            break;
                    }
                }
            EndLoop:;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"CallSid {callSession.Id}: Error during ModemTelML execution loop.");
                callSession.Status = CallStatusEnum.Failed;
                callSession.ErrorMessage = "ML execution error.";
                callSession.EndTime = DateTime.UtcNow;
                await _callSessionRepository.UpdateCallSessionFromObject(callSession);
                await _webhookManager.SendStatusUpdateWebhook(callSession.StatusCallbackUrl, callSession.Id, callSession.Status.ToString(), callSession.From, callSession.To, callSession.Direction.ToString(), errorInfo: callSession.ErrorMessage);

                if (callAnsweredByML || callSession.Status == CallStatusEnum.CallInProgress) // Check if call was active
                {
                    await modemManager.EndActiveCallAsync(); // Modem event will then fire
                }
            }

            // After loop, if call was answered and no <Connect> was encountered, and no terminal verb ended it, hangup.
            var finalCallState = await _callSessionRepository.GetCallSessionById(callSession.Id);
            if (finalCallState != null && finalCallState.Status == CallStatusEnum.CallInProgress && !connectVerbEncountered)
            {
                _logger.LogInformation($"CallSid {callSession.Id}: ModemTelML processing finished, call was InProgress and no <Connect> encountered. Hanging up.");
                await ExecuteHangupAsync(modemManager, callSession, new Hangup(), true);
            }
        }

        private bool IsCallActiveForMLExecution(CallStatusEnum status)
        {
            return status == CallStatusEnum.RingingIncoming ||
                   status == CallStatusEnum.FetchingML || // while fetching, it's still active for ML
                   status == CallStatusEnum.CallInProgress;
        }

        private Response? ParseModemTelML(string modemTelMLString, string callSid)
        {
            try
            {
                var serializer = new XmlSerializer(typeof(Response));
                using (var reader = new StringReader(modemTelMLString))
                {
                    return (Response?)serializer.Deserialize(reader);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"CallSid {callSid}: Failed to parse ModemTelML string.");
                return null;
            }
        }

        private async Task<bool> AnswerCallIfNeededAsync(IModemManager modemManager, CallSessionData callSession)
        {
            // Check current status from DB to avoid race conditions if possible
            var currentCallState = await _callSessionRepository.GetCallSessionById(callSession.Id);
            if (currentCallState != null) callSession.Status = currentCallState.Status; // Update local copy

            if (callSession.Status == CallStatusEnum.RingingIncoming || callSession.Status == CallStatusEnum.FetchingML)
            {
                _logger.LogInformation($"CallSid {callSession.Id}: Answering call.");
                bool answered = await modemManager.AnswerCallAsync();
                if (answered)
                {
                    callSession.Status = CallStatusEnum.CallInProgress;
                    callSession.AnsweredTime = DateTime.UtcNow;
                    // The ModemManager.OnCallAnswered event will also trigger, which calls CallManager.HandleCallAnswered.
                    // Ensure that HandleCallAnswered updates the DB correctly.
                    // Here, we also update our local object and can persist if HandleCallAnswered doesn't cover it immediately.
                    await _callSessionRepository.UpdateCallSessionFromObject(callSession); // Persist AnsweredTime & Status
                    return true;
                }
                else
                {
                    _logger.LogWarning($"CallSid {callSession.Id}: Failed to answer call via modem.");
                    callSession.Status = CallStatusEnum.Failed;
                    callSession.EndTime = DateTime.UtcNow;
                    await _callSessionRepository.UpdateCallSessionFromObject(callSession);
                    return false;
                }
            }
            return callSession.Status == CallStatusEnum.CallInProgress; // Already answered
        }


        private async Task ExecuteSayAsync(IModemManager modemManager, CallSessionData callSession, Say sayVerb)
        {
            _logger.LogInformation($"CallSid {callSession.Id}: Executing <Say>: '{sayVerb.Text.Substring(0, Math.Min(sayVerb.Text.Length, 30))}(...)'");
            await modemManager.LogEvent(ModemLogTypeEnum.Information, $"[ModemTelML] <Say> Text: {sayVerb.Text}", isUserGenerated: true);

            // Actual TTS streaming to modemManager.SendAudioDataAsync() will go here
            await _ttsService.SpeakAsync(callSession.Id, callSession.ModemIMEI, sayVerb.Text, sayVerb.Voice, sayVerb.Language, sayVerb.Loop);
            // If SpeakAsync is truly async and streams, this method might return before speech is done.
            // For true blocking behavior, SpeakAsync would need to be awaitable until completion.
            // The dummy service is awaitable until its delay is over.
        }

        private async Task ExecutePlayAsync(IModemManager modemManager, CallSessionData callSession, Play playVerb)
        {
            _logger.LogInformation($"CallSid {callSession.Id}: Executing <Play> URL: {playVerb.Url}");
            await modemManager.LogEvent(ModemLogTypeEnum.Information, $"[ModemTelML] <Play> URL: {playVerb.Url}", isUserGenerated: true);

            // Actual audio streaming from URL to modemManager.SendAudioDataAsync()
            await _audioPlaybackService.PlayUrlAsync(callSession.Id, callSession.ModemIMEI, playVerb.Url, playVerb.Loop);
        }

        private async Task ExecuteConnectAsync(CallSessionData callSession, Connect connectVerb)
        {
            if (connectVerb.Stream == null || string.IsNullOrEmpty(connectVerb.Stream.Url))
            {
                _logger.LogWarning($"CallSid {callSession.Id}: <Connect><Stream> verb missing URL. Cannot connect.");
                return;
            }
            _logger.LogInformation($"CallSid {callSession.Id}: Executing <Connect><Stream> URL: {connectVerb.Stream.Url}");

            // Update CallSessionData with the stream details from ModemTelML
            callSession.ClientStreamUrl = connectVerb.Stream.Url;
            callSession.ClientStreamToken = connectVerb.Stream.Token; // Token for ModemTel to auth to client's WS

            await _callSessionRepository.UpdateCallSessionFromObject(callSession); // Save new stream details

            // Initiate WebSocket connection from ModemTel to client
            await _clientStreamConnectorService.StartStreamAsync(callSession);
            // The call remains active while the stream is connected.
            // ClientStreamConnectorService or CallManager needs to handle call termination when stream ends.
        }

        private async Task ExecuteRejectAsync(IModemManager modemManager, CallSessionData callSession, Reject rejectVerb, bool callWasAlreadyAnswered)
        {
            _logger.LogInformation($"CallSid {callSession.Id}: Executing <Reject reason=\"{rejectVerb.Reason}\">");

            if (callWasAlreadyAnswered)
            {
                _logger.LogInformation($"CallSid {callSession.Id}: Call was answered, now rejecting (hanging up).");
                await modemManager.EndActiveCallAsync(); // Modem event will fire HandleCallEnded
            }
            else
            {
                _logger.LogInformation($"CallSid {callSession.Id}: Call is ringing, rejecting.");
                await modemManager.EndRingingCallsAsync(); // Modem event will fire HandleCallEnded/Missed
            }

            // The modem events (OnCallEnded/OnCallMissed) should trigger CallManager.HandleCallEnded/Missed,
            // which will update the status and send webhook.
            // We might set an intermediate status here if needed, but rely on modem events for final state.
            // For explicit tracking:
            callSession.Status = rejectVerb.Reason == RejectReason.Busy ? CallStatusEnum.Busy : CallStatusEnum.Rejected;
            callSession.EndTime = DateTime.UtcNow; // Mark end time here as definitive from ML
            callSession.ErrorMessage = $"Call rejected by application via ML ({rejectVerb.Reason}).";
            await _callSessionRepository.UpdateCallSessionFromObject(callSession);
            await _webhookManager.SendStatusUpdateWebhook(callSession.StatusCallbackUrl, callSession.Id, callSession.Status.ToString(), callSession.From, callSession.To, callSession.Direction.ToString(), errorInfo: callSession.ErrorMessage);
        }

        private async Task ExecuteHangupAsync(IModemManager modemManager, CallSessionData callSession, Hangup hangupVerb, bool callWasAnswered)
        {
            _logger.LogInformation($"CallSid {callSession.Id}: Executing <Hangup>");
            var currentDbState = await _callSessionRepository.GetCallSessionById(callSession.Id); // Get latest
            if (currentDbState == null || currentDbState.EndTime != null)
            {
                _logger.LogInformation($"CallSid {callSession.Id}: Call already ended or not found. Skipping <Hangup> execution.");
                return; // Already ended
            }

            if (callWasAnswered || currentDbState.Status == CallStatusEnum.CallInProgress)
            {
                _logger.LogInformation($"CallSid {callSession.Id}: Call InProgress, hanging up active call.");
                await modemManager.EndActiveCallAsync();
            }
            else if (currentDbState.Status == CallStatusEnum.RingingIncoming || currentDbState.Status == CallStatusEnum.FetchingML)
            {
                _logger.LogInformation($"CallSid {callSession.Id}: Call Ringing/FetchingML, ending ringing call.");
                await modemManager.EndRingingCallsAsync();
            }
            else
            {
                _logger.LogInformation($"CallSid {callSession.Id}: Call in state {currentDbState.Status}, hangup action may not apply or already handled.");
            }

            // Similar to Reject, modem events should drive the final status update.
            // For explicit tracking:
            callSession.Status = CallStatusEnum.CallEndedByApplication; // More specific than generic "Completed"
            callSession.EndTime = DateTime.UtcNow;
            callSession.ErrorMessage = "Call ended by application via ML <Hangup>."; // Or null if not an error
            await _callSessionRepository.UpdateCallSessionFromObject(callSession);
            await _webhookManager.SendStatusUpdateWebhook(callSession.StatusCallbackUrl, callSession.Id, callSession.Status.ToString(), callSession.From, callSession.To, callSession.Direction.ToString(), errorInfo: callSession.ErrorMessage);
        }

        private async Task HandleEmptyOrInvalidML(CallSessionData callSession)
        {
            var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(callSession.ModemIMEI);
            if (modemManager != null)
            {
                _logger.LogInformation($"CallSid {callSession.Id}: Ending ringing call due to empty/invalid ML.");
                await modemManager.EndRingingCallsAsync();
            }
            callSession.Status = CallStatusEnum.Failed;
            callSession.ErrorMessage = "ModemTelML was empty or invalid.";
            callSession.EndTime = DateTime.UtcNow;
            await _callSessionRepository.UpdateCallSessionFromObject(callSession);
            await _webhookManager.SendStatusUpdateWebhook(callSession.StatusCallbackUrl, callSession.Id, callSession.Status.ToString(), callSession.From, callSession.To, callSession.Direction.ToString(), errorInfo: callSession.ErrorMessage);
        }
    }
}
