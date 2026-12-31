using Microsoft.Extensions.Logging;
using MTCore.Entities.Phone.Call;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Audio;
using MTInfrastructure.Repositories.Phone;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Reactive;
using System.Reactive.Linq;
using System.Text;

namespace MTInfrastructure.Managers.Phone
{
    public class ClientStreamConnectorService : IDisposable
    {
        private readonly TimeSpan _connectTimeout;

        private readonly ILogger _logger;
        private CallManager _callManager;
        private readonly CallSessionRepository _callSessionRepository;
        private readonly ConcurrentDictionary<string, (ClientWebSocket WebSocket, CancellationTokenSource Cts)> _activeStreams;

        public ClientStreamConnectorService(
            ILogger logger,
            CallSessionRepository callSessionRepository,
            TimeSpan? connectTimeout = null
        )
        {
            _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10);
            _logger = logger;
            _callSessionRepository = callSessionRepository;
            _activeStreams = new ConcurrentDictionary<string, (ClientWebSocket, CancellationTokenSource)>();
        }

        public void SetDependencies(CallManager callManager)
        {
            _callManager = callManager;
        }

        public async Task<bool> StartStreamAsync(CallSessionData callSession, string? token = null)
        {
            var clientWebSocket = new ClientWebSocket();
            var cts = new CancellationTokenSource();

            try
            {
                Uri streamUri = new Uri(callSession.ClientStreamUrl);
                clientWebSocket.Options.SetRequestHeader("X-Audio-Sample-Rate", callSession.AudioSampleRate.ToString());
                clientWebSocket.Options.SetRequestHeader("X-Audio-Format", "pcm_s16le");
                clientWebSocket.Options.SetRequestHeader("X-Audio-Channels", "1");
                if (!string.IsNullOrWhiteSpace(token))
                {
                    clientWebSocket.Options.SetRequestHeader("Authorization", $"Bearer {token.Trim()}");
                }
                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
                {
                    connectCts.CancelAfter(_connectTimeout);
                    await clientWebSocket.ConnectAsync(streamUri, connectCts.Token);
                }

                if (_activeStreams.TryAdd(callSession.Id, (clientWebSocket, cts)))
                {
                    var currentCall = await _callSessionRepository.GetCallSessionById(callSession.Id);
                    if (currentCall == null || !CallSessionRepository.ActiveStatuses.Contains(currentCall.Status))
                    {
                        await CloseStreamAsync(callSession.Id, WebSocketCloseStatus.NormalClosure, "Call already ended");
                        return false;
                    }
                    callSession = currentCall;

                    _ = HandleModemToClientAudioAsync(callSession, clientWebSocket, cts.Token);
                    _ = HandleModemToClientDtmfAsync(callSession, clientWebSocket, cts.Token);
                    _ = HandleClientToModemMessagesAsync(callSession, clientWebSocket, cts.Token);

                    if (!_activeStreams.ContainsKey(callSession.Id)) _callManager.RemoveCallSubscriptions(callSession.Id);

                    return true;
                }
                else
                {
                    _logger.LogWarning($"Call {callSession.Id}: Could not add stream to active dictionary, already exists or failed. Closing connection.");

                    await clientWebSocket.CloseAsync(WebSocketCloseStatus.InternalServerError, "Failed to register stream", CancellationToken.None);
                    clientWebSocket.Dispose();
                    cts.Dispose();

                    return false;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Call {callSession.Id}: Error connecting to the stream of the app at {HttpUrl.GetHost(callSession.ClientStreamUrl)} ({ex.GetType().Name}).");

                clientWebSocket.Dispose();
                cts.Dispose();
                // Optionally, update call status to failed or send a webhook.

                return false;
            }
        }

        private async Task HandleModemToClientAudioAsync(CallSessionData callSession, ClientWebSocket webSocket, CancellationToken token)
        {
            var audioSubscriptionResult = _callManager.SubscribeToCallAudioByData(callSession);
            if (!audioSubscriptionResult.Success || audioSubscriptionResult.Data == null)
            {
                await CloseStreamAsync(callSession.Id, WebSocketCloseStatus.InternalServerError, "Audio subscription failed", true);
                return;
            }

            try
            {
                var cancellationObservable = Observable.Create<Unit>(observer =>
                {
                    return token.Register(() => observer.OnCompleted());
                });


                await audioSubscriptionResult.Data
                    .TakeUntil(cancellationObservable)
                    .ForEachAsync(async audioData =>
                    {
                        if (webSocket.State == WebSocketState.Open && !token.IsCancellationRequested)
                        {
                            try
                            {
                                await webSocket.SendAsync(new ArraySegment<byte>(audioData), WebSocketMessageType.Binary, true, token);
                            }
                            catch (OperationCanceledException) { /** IGNORE **/ }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, $"Call {callSession.Id}: Error in modem to client audio streaming.");
                            }

                            _logger.LogDebug($"Call {callSession.Id}: Sent {audioData.Length} bytes of audio data.");
                        }
                    }, token);
            }
            catch (OperationCanceledException) { /** IGNORE **/ }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Call {callSession.Id}: Error in modem to client audio streaming.");
            }
        }

        private async Task HandleModemToClientDtmfAsync(CallSessionData callSession, ClientWebSocket webSocket, CancellationToken token)
        {
            var dtmfSubscriptionResult = await _callManager.SubscribeToCallDTMFByData(callSession);
            if (!dtmfSubscriptionResult.Success || dtmfSubscriptionResult.Data == null)
            {
                _logger.LogWarning($"Call {callSession.Id}: Failed to subscribe to modem DTMF for client stream (this might be normal if no DTMF occurs).");
                // Not a fatal error for the stream itself, unlike audio.
                return;
            }
            _logger.LogInformation($"Call {callSession.Id}: Subscribed to modem DTMF for client stream.");

            try
            {
                var cancellationObservable = Observable.Create<Unit>(observer =>
                {
                    return token.Register(() => observer.OnCompleted());
                });

                await dtmfSubscriptionResult.Data
                   .TakeUntil(cancellationObservable)
                   .ForEachAsync(async dtmfDigit =>
                   {
                       if (webSocket.State == WebSocketState.Open && !token.IsCancellationRequested)
                       {
                           string dtmfMessage = $"DTMF:{dtmfDigit}";
                           var messageBytes = Encoding.UTF8.GetBytes(dtmfMessage);
                           await webSocket.SendAsync(new ArraySegment<byte>(messageBytes), WebSocketMessageType.Text, true, token);
                       }
                   }, token);
            }
            catch (OperationCanceledException) { /** IGNORE **/ }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Call {callSession.Id}: Error in modem to client DTMF streaming.");
            }
        }


        private async Task HandleClientToModemMessagesAsync(CallSessionData callSession, ClientWebSocket webSocket, CancellationToken token)
        {
            var buffer = new byte[8192];
            var lostStart = new LostStreamStart(callSession.AudioSampleRate);
            try
            {
                while (webSocket.State == WebSocketState.Open && !token.IsCancellationRequested)
                {
                    var result = await webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                    if (token.IsCancellationRequested) break;

                    if (result.MessageType == WebSocketMessageType.Binary)
                    {
                        var audioData = new byte[result.Count];
                        Array.Copy(buffer, 0, audioData, 0, result.Count);
                        var sent = await _callManager.SendAudioToCallWithModemImei(callSession.ModemIMEI, audioData);
                        await AddCallLogAsync(callSession.Id, lostStart.Add(audioData.Length, sent.Success && sent.Code == null));
                    }
                    else if (result.MessageType == WebSocketMessageType.Text)
                    {
                        string message = Encoding.UTF8.GetString(buffer, 0, result.Count);
                        if (message.StartsWith("DTMF:"))
                        {
                            var digits = message.Substring("DTMF:".Length);
                            await _callManager.SendDtmf(callSession.ModemIMEI, digits);
                        }
                        else if (message == "clear")
                        {
                            await _callManager.ClearBufferedAudio(callSession.ModemIMEI);
                        }
                        // Add other commands like mute/unmute if needed via WebSocket
                    }
                    else if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await CloseStreamAsync(callSession.Id, WebSocketCloseStatus.NormalClosure, "Client initiated close", true);
                        break;
                    }
                }
            }
            catch (WebSocketException ex) when (ex.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely || ex.InnerException is OperationCanceledException) { /** IGNORE **/ }
            catch (OperationCanceledException) { /** IGNORE **/ }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Call {callSession.Id}: Error receiving from client WebSocket.");
            }

            await AddCallLogAsync(callSession.Id, lostStart.Finish());
            if (!token.IsCancellationRequested)
            {
                await CloseStreamAsync(callSession.Id, WebSocketCloseStatus.EndpointUnavailable, "Client connection lost", true);
            }
        }

        private async Task AddCallLogAsync(string callId, string? line)
        {
            if (line == null) return;
            try
            {
                await _callSessionRepository.AddLogToCallSession(callId, line);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Call {callId}: a line could not be added to the call log ({ex.GetType().Name}).");
            }
        }

        public async Task CloseStreamAsync(string callId, WebSocketCloseStatus closeStatus, string reason, bool endCall = false)
        {
            if (_activeStreams.TryRemove(callId, out var streamInfo))
            {
                try
                {
                    if (streamInfo.WebSocket.State == WebSocketState.Open || streamInfo.WebSocket.State == WebSocketState.CloseReceived)
                    {
                        var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        await streamInfo.WebSocket.CloseAsync(closeStatus, reason, closeCts.Token);
                    }
                }
                catch (OperationCanceledException) { /** IGNORE **/ }
                catch (WebSocketException ex) when (ex.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely) { /** IGNORE **/ }
                catch (Exception ex)
                {
                    _logger.LogError(ex, $"CallSid {callId}: Error during WebSocket explicit close.");
                }
                finally
                {
                    streamInfo.Cts.Cancel();
                    streamInfo.WebSocket.Dispose();
                    streamInfo.Cts.Dispose();

                    _callManager.RemoveCallSubscriptions(callId);
                    if (endCall) await _callManager.EndCallAfterStreamClosed(callId);
                }
            }
        }

        public void Dispose()
        {
            var callIds = _activeStreams.Keys.ToList();
            foreach (var callId in callIds)
            {
                _ = CloseStreamAsync(callId, WebSocketCloseStatus.NormalClosure, "Service shutting down", true);
            }
        }
    }
}
