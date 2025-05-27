using Microsoft.Extensions.Logging;
using MTCore.Entities.Phone.Call;
using MTInfrastructure.Managers.ModemPorts;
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
        private readonly ILogger<ClientStreamConnectorService> _logger;
        private CallManager _callManager;
        private readonly CallSessionRepository _callSessionRepository;
        private readonly ModemPortsManager _modemPortsManager;
        private readonly ConcurrentDictionary<string, (ClientWebSocket WebSocket, CancellationTokenSource Cts)> _activeStreams;

        public ClientStreamConnectorService(
            ILogger<ClientStreamConnectorService> logger,
            CallSessionRepository callSessionRepository,
            ModemPortsManager modemPortsManager
        )
        {
            _logger = logger;
            _modemPortsManager = modemPortsManager;
            _callSessionRepository = callSessionRepository;
            _activeStreams = new ConcurrentDictionary<string, (ClientWebSocket, CancellationTokenSource)>();
        }

        public void SetDependencies(CallManager callManager)
        {
            _callManager = callManager;
        }

        public async Task<bool> StartStreamAsync(CallSessionData callSession)
        {
            var clientWebSocket = new ClientWebSocket();
            var cts = new CancellationTokenSource();

            // How the token is passed depends on client expectation.
            // Option 1: Query Parameter (Client includes it in StreamUrl)
            // No extra action needed here if token is already in callSession.ClientStreamUrl

            try
            {
                Uri streamUri = new Uri(callSession.ClientStreamUrl);
                await clientWebSocket.ConnectAsync(streamUri, cts.Token);

                if (_activeStreams.TryAdd(callSession.Id, (clientWebSocket, cts)))
                {
                    _ = HandleModemToClientAudioAsync(callSession, clientWebSocket, cts.Token);
                    _ = HandleModemToClientDtmfAsync(callSession, clientWebSocket, cts.Token);
                    _ = HandleClientToModemMessagesAsync(callSession, clientWebSocket, cts.Token);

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
                _logger.LogError(ex, $"Call {callSession.Id}: Error connecting to client WebSocket {callSession.ClientStreamUrl}.");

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
                await CloseStreamAsync(callSession.Id, WebSocketCloseStatus.InternalServerError, "Audio subscription failed");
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
                        await _callManager.SendAudioToCallWithModemImei(callSession.ModemIMEI, audioData);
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
                        await CloseStreamAsync(callSession.Id, WebSocketCloseStatus.NormalClosure, "Client initiated close");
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
        }

        public async Task CloseStreamAsync(string callId, WebSocketCloseStatus closeStatus, string reason)
        {
            if (_activeStreams.TryRemove(callId, out var streamInfo))
            {
                try
                {
                    if (!streamInfo.Cts.IsCancellationRequested)
                    {
                        streamInfo.Cts.Cancel();
                    }
                    if (streamInfo.WebSocket.State == WebSocketState.Open || streamInfo.WebSocket.State == WebSocketState.CloseReceived)
                    {
                        var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        await streamInfo.WebSocket.CloseAsync(closeStatus, reason, closeCts.Token);
                    }
                }
                catch (OperationCanceledException) { /** IGNORE **/ }
                catch (Exception ex)
                {
                    _logger.LogError(ex, $"CallSid {callId}: Error during WebSocket explicit close.");
                }
                finally
                {
                    streamInfo.WebSocket.Dispose();
                    streamInfo.Cts.Dispose();

                    await _callManager.UnsubscribeFromCallAudio(callId);

                    var callSession = await _callSessionRepository.GetCallSessionById(callId);
                    if (callSession != null && callSession.Status == CallStatusEnum.CallInProgress && !string.IsNullOrEmpty(callSession.ClientStreamUrl))
                    {
                        var (_, modemManager) = _modemPortsManager.GetModemByIMEI(callSession.ModemIMEI);
                        if (modemManager != null)
                        {
                            // This will trigger modem events, leading to CallManager.HandleCallEnded
                            bool hangupSuccess = await modemManager.EndActiveCallAsync();
                            if (!hangupSuccess)
                            {
                                _logger.LogWarning($"CallSid {callId}: Failed to command modem to hang up after stream closed.");
                                // Potentially update call status to a failed/error state directly if modem command fails
                                // However, CallManager.HandleCallEnded should be the primary place for DB updates on call end.
                            }
                        }
                        else
                        {
                            _logger.LogWarning($"CallSid {callId}: Modem not found to hang up call after stream closed.");
                        }
                    }
                }
            }
        }

        public void Dispose()
        {
            var callIds = _activeStreams.Keys.ToList();
            foreach (var callId in callIds)
            {
                _ = CloseStreamAsync(callId, WebSocketCloseStatus.NormalClosure, "Service shutting down");
            }
        }
    }
}
