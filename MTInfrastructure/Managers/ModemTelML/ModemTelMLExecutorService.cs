using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using MTCore.Entities.ModemTelML;
using MTCore.Entities.Phone.Call;
using MTCore.Interfaces.Audio;
using MTCore.Interfaces.Modem;
using MTInfrastructure.Managers.Audio;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Managers.Phone;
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
        private readonly AudioPlaybackService _audioPlaybackService;

        public ModemTelMLExecutorService(
            ILogger<ModemTelMLExecutorService> logger,
            ModemPortsManager modemPortsManager,
            ClientStreamConnectorService clientStreamConnectorService,
            CallSessionRepository callSessionRepository,
            ITTSService ttsService,
            AudioPlaybackService audioPlaybackService
        )
        {
            _logger = logger;
            _modemPortsManager = modemPortsManager;
            _clientStreamConnectorService = clientStreamConnectorService;
            _callSessionRepository = callSessionRepository;
            _ttsService = ttsService;
            _audioPlaybackService = audioPlaybackService;
        }

        public async Task ExecuteMLAsync(CallSessionData callSession, string modemTelMLString)
        {
            Response? modemTelMLResponse = ParseModemTelML(modemTelMLString, callSession.Id);
            if (modemTelMLResponse == null || modemTelMLResponse.Verbs == null || modemTelMLResponse.Verbs.Count == 0)
            {
                await HandleEmptyOrInvalidML(callSession);
                return;
            }

            var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(callSession.ModemIMEI);
            if (modemManager == null)
            {
                _logger.LogError($"CallSid {callSession.Id}: Modem IMEI {callSession.ModemIMEI} not found or manager not available. Cannot execute ML.");
                await _callSessionRepository.SetFailedCallSessionStatus(callSession.Id, "Modem IMEI not found or manager not available.");
                return;
            }

            bool callAnsweredByML = false;
            bool connectVerbEncountered = false;

            try
            {
                foreach (var verb in modemTelMLResponse.Verbs)
                {
                    var currentCallState = await _callSessionRepository.GetCallSessionById(callSession.Id);
                    if (currentCallState == null || currentCallState.Status != CallStatusEnum.RingingIncoming)
                    {
                        _logger.LogInformation($"CallSid {callSession.Id}: Call no longer active ({currentCallState?.Status}). Stopping ML execution.");
                        break;
                    }

                    callSession.Status = currentCallState.Status;
                    callSession.AnsweredTime = currentCallState.AnsweredTime;

                    switch (verb)
                    {
                        case Say sayVerb:
                            if (!callAnsweredByML) {
                                callAnsweredByML = await AnswerCallIfNeededAsync(modemManager, callSession);
                            }

                            if (callAnsweredByML)
                            {
                                await ExecuteSayAsync(modemManager, callSession, sayVerb);
                            }
                            break;

                        case Play playVerb:
                            if (!callAnsweredByML)
                            {
                                callAnsweredByML = await AnswerCallIfNeededAsync(modemManager, callSession);
                            }

                            if (callAnsweredByML)
                            {
                                await ExecutePlayAsync(modemManager, callSession, playVerb);
                            }
                            break;

                        case Connect connectVerb:
                            connectVerbEncountered = true;
                            if (!callAnsweredByML)
                            {
                                callAnsweredByML = await AnswerCallIfNeededAsync(modemManager, callSession);
                            }

                            if (callAnsweredByML)
                            {
                                await ExecuteConnectAsync(callSession, connectVerb);
                            }
                            // For simplicity, let's assume <Connect> is the last effective action for now regarding ML doc.
                            goto EndLoop;

                        case Hangup hangupVerb:
                        case Reject rejectVerb:
                            await ExecuteHangupOrRejectAsync(modemManager, callSession);
                            goto EndLoop;

                        case Redirect redirectVerb:
                            // todo redirect
                            //await ExecuteRedirectAsync(modemManager, callSession, redirectVerb, callAnsweredByML);
                            //goto EndLoop;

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

                await _callSessionRepository.SetFailedCallSessionStatus(callSession.Id, $"ML execution error: {ex.Message}");
                if (callAnsweredByML || callSession.Status == CallStatusEnum.CallInProgress)
                {
                    await modemManager.EndActiveCallAsync();
                }
            }

            // After loop, if call was answered and no <Connect> was encountered, and no terminal verb ended it, hangup.
            var finalCallState = await _callSessionRepository.GetCallSessionById(callSession.Id);
            if (finalCallState != null && finalCallState.Status == CallStatusEnum.CallInProgress && !connectVerbEncountered)
            {
                await ExecuteHangupOrRejectAsync(modemManager, callSession);
            }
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
            if (callSession.Status == CallStatusEnum.RingingIncoming)
            {
                bool answered = await modemManager.AnswerCallAsync();
                if (answered)
                {
                    await Task.Delay(500); // Wait a bit to allow OnCallAnswered to fire and set status to call in progress // todo how much to wait or find better way
                    return true;
                }
                else
                {
                    await _callSessionRepository.SetFailedCallSessionStatus(callSession.Id, "Failed to answer call by modem.");
                    return false;
                }
            }

            return callSession.Status == CallStatusEnum.CallInProgress;
        }

        private async Task ExecuteSayAsync(IModemManager modemManager, CallSessionData callSession, Say sayVerb)
        {
            var dataToSpeak = await _ttsService.SpeakAsync(sayVerb.Text, modemManager.AudioSampleRate, modemManager.AudioBitsPerSample, sayVerb.Voice, sayVerb.Language);
            int looped = 0;

            double durationMs = (double)(dataToSpeak.Length * 1000.0) / (double)((modemManager.AudioBitsPerSample / 8) * modemManager.AudioSampleRate);
            int awaitTime = (int)(durationMs + 1000);

            while (looped < sayVerb.Loop)
            {
                await modemManager.SendAudioDataAsync(dataToSpeak);
                looped++;
            }

            await Task.Delay(awaitTime * sayVerb.Loop);
        }

        private async Task ExecutePlayAsync(IModemManager modemManager, CallSessionData callSession, Play playVerb)
        {
            var dataToPlay = await _audioPlaybackService.PlayUrlAsync(playVerb.Url);
            int looped = 0;

            double durationMs = (double)(dataToPlay.Length * 1000.0) / (double)((modemManager.AudioBitsPerSample / 8) * modemManager.AudioSampleRate);
            int awaitTime = (int)(durationMs + 1000);

            while (looped < playVerb.Loop)
            {
                await modemManager.SendAudioDataAsync(dataToPlay);              
                looped++;
            }

            await Task.Delay(awaitTime * playVerb.Loop);
        }

        private async Task<bool> ExecuteConnectAsync(CallSessionData callSession, Connect connectVerb)
        {
            // Validate
            if (connectVerb.Stream == null || string.IsNullOrEmpty(connectVerb.Stream.Url))
            {
                return false;
            }

            callSession.ClientStreamUrl = connectVerb.Stream.Url;

            // Update to DB
            var updateDefinition = Builders<CallSessionData>.Update
                .Set(x => x.ClientStreamUrl, callSession.ClientStreamUrl);
            await _callSessionRepository.UpdateCallSession(callSession.Id, updateDefinition); 

            // Initiate WebSocket connection from ModemTel to client
            return await _clientStreamConnectorService.StartStreamAsync(callSession);
        }

        private async Task ExecuteHangupOrRejectAsync(IModemManager modemManager, CallSessionData callSession)
        {
            if (callSession.Status == CallStatusEnum.CallInProgress)
            {
                await modemManager.EndActiveCallAsync();
            }
            else if (callSession.Status == CallStatusEnum.RingingIncoming)
            {
                await modemManager.EndRingingCallsAsync();
            }

            await Task.Delay(500); // Wait a bit to allow OnCallEnded/Missed to fire // todo how much to wait or find better way
        }

        private async Task HandleEmptyOrInvalidML(CallSessionData callSession)
        {
            var (modemInfo, modemManager) = _modemPortsManager.GetModemByIMEI(callSession.ModemIMEI);
            if (modemManager != null)
            {
                await modemManager.EndRingingCallsAsync();
            }

            await _callSessionRepository.SetFailedCallSessionStatus(callSession.Id, "ModemTelML was empty or invalid.");
        }
    }
}
