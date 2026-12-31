using MTCore.Entities.Modem;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using MTCore.Entities.ModemTelML;
using MTCore.Entities.Phone.Call;
using MTCore.Interfaces.Audio;
using MTCore.Interfaces.Modem;
using MTInfrastructure.Managers.Audio;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Managers.Phone;
using MTInfrastructure.Managers.Recordings;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Webhook;
using MTInfrastructure.Repositories.Phone;
using System.Xml.Serialization;

namespace MTInfrastructure.Managers.ModemTelML
{
    public class ModemTelMLExecutorService
    {
        private const int MaxRedirects = 10;

        private readonly ILogger<ModemTelMLExecutorService> _logger;
        private readonly WebhookManager _webhookManager;

        private readonly ModemPortsManager _modemPortsManager;
        private readonly ClientStreamConnectorService _clientStreamConnectorService;
        private readonly CallSessionRepository _callSessionRepository;

        private readonly ITTSService _ttsService;
        private readonly AudioPlaybackService _audioPlaybackService;
        private readonly RecordingManager _recordingManager;
        private readonly CallSoundStart _soundStart = new CallSoundStart();

        public ModemTelMLExecutorService(
            ILogger<ModemTelMLExecutorService> logger,
            ModemPortsManager modemPortsManager,
            ClientStreamConnectorService clientStreamConnectorService,
            CallSessionRepository callSessionRepository,
            ITTSService ttsService,
            AudioPlaybackService audioPlaybackService,
            WebhookManager webhookManager,
            RecordingManager recordingManager
        )
        {
            _logger = logger;
            _modemPortsManager = modemPortsManager;
            _clientStreamConnectorService = clientStreamConnectorService;
            _callSessionRepository = callSessionRepository;
            _ttsService = ttsService;
            _audioPlaybackService = audioPlaybackService;
            _webhookManager = webhookManager;
            _recordingManager = recordingManager;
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

            string? currentUrl = callSession.StatusCallbackUrl;
            int redirects = 0;
            bool callAnsweredByML = false;
            bool connectVerbEncountered = false;

            try
            {
                var verbs = new Queue<VerbBase>(modemTelMLResponse.Verbs);
                while (verbs.TryDequeue(out var verb))
                {
                    var currentCallState = await _callSessionRepository.GetCallSessionById(callSession.Id);
                    if (currentCallState == null || (currentCallState.Status != CallStatusEnum.RingingIncoming && currentCallState.Status != CallStatusEnum.CallInProgress))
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
                                await ExecutePlayAsync(modemManager, callSession, currentUrl, playVerb);
                            }
                            break;

                        case Connect connectVerb:
                            if (!callAnsweredByML)
                            {
                                callAnsweredByML = await AnswerCallIfNeededAsync(modemManager, callSession);
                            }

                            if (callAnsweredByML)
                            {
                                connectVerbEncountered = await ExecuteConnectAsync(callSession, connectVerb);
                                if (!connectVerbEncountered)
                                {
                                    await _callSessionRepository.AddLogToCallSession(callSession.Id, "Connect failed: the stream could not be opened.");
                                }
                            }
                            // For simplicity, let's assume <Connect> is the last effective action for now regarding ML doc.
                            goto EndLoop;

                        case Hangup hangupVerb:
                        case Reject rejectVerb:
                            await ExecuteHangupOrRejectAsync(modemManager, callSession);
                            goto EndLoop;

                        case Redirect redirectVerb:
                            redirects++;
                            if (redirects > MaxRedirects || !HttpUrl.TryResolve(currentUrl, redirectVerb.Url, out var redirectUri))
                            {
                                await _callSessionRepository.AddLogToCallSession(callSession.Id, redirects > MaxRedirects ? "Redirect stopped: too many redirects." : "Redirect stopped: only http and https URLs are supported.");
                                await ExecuteHangupOrRejectAsync(modemManager, callSession);
                                goto EndLoop;
                            }

                            var redirectResult = await _webhookManager.RequestCallInstructions(callSession, redirectUri.ToString(), callSession.Status == CallStatusEnum.CallInProgress ? "in-progress" : "incoming");
                            var redirectResponse = redirectResult.Success ? ParseModemTelML(redirectResult.Data ?? string.Empty, callSession.Id) : null;
                            if (redirectResponse?.Verbs == null || redirectResponse.Verbs.Count == 0)
                            {
                                await _callSessionRepository.AddLogToCallSession(callSession.Id, $"Redirect stopped: {redirectResult.Code ?? "the new instructions were empty or invalid"}.");
                                await ExecuteHangupOrRejectAsync(modemManager, callSession);
                                goto EndLoop;
                            }

                            currentUrl = redirectUri.ToString();
                            verbs = new Queue<VerbBase>(redirectResponse.Verbs);
                            break;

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

                await _callSessionRepository.SetFailedCallSessionStatus(callSession.Id, $"ML execution error ({ex.GetType().Name})");
                if (callAnsweredByML || callSession.Status == CallStatusEnum.CallInProgress)
                {
                    await modemManager.EndActiveCallAsync();
                }
            }

            // After loop, if call was answered and no <Connect> was encountered, and no terminal verb ended it, hangup.
            var finalCallState = await _callSessionRepository.GetCallSessionById(callSession.Id);
            if (finalCallState != null && finalCallState.Status == CallStatusEnum.CallInProgress && !connectVerbEncountered)
            {
                callSession.Status = finalCallState.Status;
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
                if (await AnswerCallAsync(modemManager, callSession) == CallAnswerResultEnum.Answered)
                {
                    for (int i = 0; i < 50 && callSession.Status == CallStatusEnum.RingingIncoming; i++)
                    {
                        await Task.Delay(100);
                        var currentCall = await _callSessionRepository.GetCallSessionById(callSession.Id);
                        if (currentCall == null) return false;
                        callSession.Status = currentCall.Status;
                        callSession.AnsweredTime = currentCall.AnsweredTime;
                    }
                    if (callSession.Status != CallStatusEnum.CallInProgress && callSession.Status != CallStatusEnum.RingingIncoming) return false;
                    return await _recordingManager.WaitForAnnouncement(callSession);
                }
                return false;
            }

            return callSession.Status == CallStatusEnum.CallInProgress && await _recordingManager.WaitForAnnouncement(callSession);
        }

        public Task<CallAnswerResultEnum> AnswerCallAsync(IModemManager modemManager, CallSessionData callSession)
        {
            const string reason = "The modem could not answer the call, so it was rejected.";
            return new IncomingAnswerGuard
            {
                Answer = modemManager.AnswerCallAsync,
                MarkFailed = () => _callSessionRepository.UpdateCallSessionInStatus(callSession.Id, new[] { CallStatusEnum.RingingIncoming }, Builders<CallSessionData>.Update
                    .Set(c => c.Status, CallStatusEnum.Failed)
                    .Set(c => c.EndTime, DateTime.UtcNow)
                    .Push(c => c.Logs, reason)),
                Reject = async () =>
                {
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        if (modemManager.IsInCall ? await modemManager.EndActiveCallAsync() : await modemManager.EndRingingCallsAsync()) return;
                        if (!modemManager.IsInCall && modemManager.RingingIncomingCall == null) return;
                        await Task.Delay(500);
                    }
                    _logger.LogWarning($"Call {callSession.Id}: could not reject the call.");
                },
                Notify = () => string.IsNullOrEmpty(callSession.StatusCallbackUrl) ? Task.CompletedTask : _webhookManager.SendCallFailedEvent(callSession, "ANSWER_FAILED", reason)
            }.Run();
        }

        private async Task ExecuteSayAsync(IModemManager modemManager, CallSessionData callSession, Say sayVerb)
        {
            var dataToSpeak = await _ttsService.SpeakAsync(sayVerb.Text, modemManager.AudioSampleRate, modemManager.AudioBitsPerSample, sayVerb.Voice, sayVerb.Language);
            if (dataToSpeak.Length == 0)
            {
                await _callSessionRepository.AddLogToCallSession(callSession.Id, $"Say was silent: no speech for voice '{sayVerb.Voice}' and language '{sayVerb.Language}'. Check that a matching voice is installed.");
                return;
            }

            double durationMs = (double)(dataToSpeak.Length * 1000.0) / (double)((modemManager.AudioBitsPerSample / 8) * modemManager.AudioSampleRate);
            int awaitTime = (int)(durationMs + 1000);

            for (int looped = 0; looped < sayVerb.Loop; looped++)
            {
                if (looped > 0) await modemManager.SendAudioDataAsync(dataToSpeak);
                else if (!await StartSoundAsync(modemManager, callSession, dataToSpeak, "Say")) return;
            }

            await Task.Delay(awaitTime * sayVerb.Loop);
        }

        private async Task<bool> StartSoundAsync(IModemManager modemManager, CallSessionData callSession, byte[] sound, string verb)
        {
            string? problem = await _soundStart.SendFirst(modemManager, sound);
            if (problem != null) await _callSessionRepository.AddLogToCallSession(callSession.Id, $"{verb} was not heard: {problem}");
            return problem == null;
        }

        private async Task ExecutePlayAsync(IModemManager modemManager, CallSessionData callSession, string? baseUrl, Play playVerb)
        {
            var dataToPlay = await _audioPlaybackService.PlayUrlAsync(baseUrl, playVerb.Url, modemManager.AudioSampleRate);
            if (dataToPlay.Length == 0) return;

            int bytesPerSecond = modemManager.AudioSampleRate * 2;
            const int maxAheadMs = 2000;
            double sentMs = 0;
            byte[] firstPiece = dataToPlay.AsSpan(0, Math.Min(bytesPerSecond, dataToPlay.Length)).ToArray();
            if (!await StartSoundAsync(modemManager, callSession, firstPiece, "Play")) return;
            bool isFirstPiece = true;
            var clock = System.Diagnostics.Stopwatch.StartNew();

            for (int looped = 0; playVerb.Loop <= 0 || looped < playVerb.Loop; looped++)
            {
                for (int offset = 0; offset < dataToPlay.Length; offset += bytesPerSecond)
                {
                    double aheadMs = sentMs - clock.Elapsed.TotalMilliseconds;
                    if (aheadMs > maxAheadMs) await Task.Delay((int)(aheadMs - maxAheadMs));
                    if (!modemManager.IsInCall) return;

                    int size = Math.Min(bytesPerSecond, dataToPlay.Length - offset);
                    if (!isFirstPiece) await modemManager.SendAudioDataAsync(dataToPlay.AsSpan(offset, size).ToArray());
                    isFirstPiece = false;
                    sentMs += size * 1000.0 / bytesPerSecond;
                }
            }

            double remainingMs = sentMs - clock.Elapsed.TotalMilliseconds + 500;
            if (remainingMs > 0 && modemManager.IsInCall) await Task.Delay((int)remainingMs);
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
            return await _clientStreamConnectorService.StartStreamAsync(callSession, connectVerb.Stream.Token);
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
