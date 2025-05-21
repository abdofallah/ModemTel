using Microsoft.Extensions.Logging;
using MTCore.Entities.Phone.Call;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Repositories.Phone;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Reactive.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MTInfrastructure.Managers.Phone
{
    public class ClientStreamConnectorService : IDisposable
    {
        private readonly ILogger<ClientStreamConnectorService> _logger;
        private readonly CallManager _callManager;
        private readonly CallSessionRepository _callSessionRepository;
        private readonly ModemPortsManager _modemPortsManager;
        private readonly ConcurrentDictionary<string, (ClientWebSocket WebSocket, CancellationTokenSource Cts)> _activeStreams;

        public ClientStreamConnectorService(
            ILogger<ClientStreamConnectorService> logger,
            CallManager callManager,
            CallSessionRepository callSessionRepository,
            ModemPortsManager modemPortsManager
        )
        {
            _logger = logger;
            _callManager = callManager;
            _modemPortsManager = modemPortsManager;
            _callSessionRepository = callSessionRepository;
            _activeStreams = new ConcurrentDictionary<string, (ClientWebSocket, CancellationTokenSource)>();
        }

        public async Task StartStreamAsync(CallSessionData callSession)
        {
            if (string.IsNullOrEmpty(callSession.ClientStreamUrl))
            {
                _logger.LogWarning($"Call {callSession.Id}: ClientStreamUrl is not set. Cannot connect WebSocket.");
                return;
            }

            var clientWebSocket = new ClientWebSocket();
            var cts = new CancellationTokenSource();

            // How the token is passed depends on client expectation.
            // Option 1: Query Parameter (Client includes it in StreamUrl)
            // No extra action needed here if token is already in callSession.ClientStreamUrl

            // Option 2: Custom Header
            // if (!string.IsNullOrEmpty(callSession.ClientStreamToken))
            // {
            //     clientWebSocket.Options.SetRequestHeader("Authorization", $"Bearer {callSession.ClientStreamToken}");
            //     // Or a custom header: clientWebSocket.Options.SetRequestHeader("X-Stream-Token", callSession.ClientStreamToken);
            // }

            try
            {
                _logger.LogInformation($"Call {callSession.Id}: Attempting to connect to client WebSocket: {callSession.ClientStreamUrl}");
                Uri streamUri = new Uri(callSession.ClientStreamUrl);
                await clientWebSocket.ConnectAsync(streamUri, cts.Token);
                _logger.LogInformation($"Call {callSession.Id}: Connected to client WebSocket: {callSession.ClientStreamUrl}");

                if (_activeStreams.TryAdd(callSession.Id, (clientWebSocket, cts)))
                {
                    // Start tasks for bidirectional streaming
                    _ = HandleModemToClientAudioAsync(callSession, clientWebSocket, cts.Token);
                    _ = HandleModemToClientDtmfAsync(callSession, clientWebSocket, cts.Token);
                    _ = HandleClientToModemMessagesAsync(callSession, clientWebSocket, cts.Token);
                }
                else
                {
                    _logger.LogWarning($"Call {callSession.Id}: Could not add stream to active dictionary, already exists or failed. Closing connection.");
                    await clientWebSocket.CloseAsync(WebSocketCloseStatus.InternalServerError, "Failed to register stream", CancellationToken.None);
                    clientWebSocket.Dispose();
                    cts.Dispose();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Call {callSession.Id}: Error connecting to client WebSocket {callSession.ClientStreamUrl}.");
                clientWebSocket.Dispose();
                cts.Dispose();
                // Optionally, update call status to failed or send a webhook.
            }
        }

        private async Task HandleModemToClientAudioAsync(CallSessionData callSession, ClientWebSocket webSocket, CancellationToken token)
        {
            var audioSubscriptionResult = _callManager.SubscribeToCallAudioByData(callSession);
            if (!audioSubscriptionResult.Success || audioSubscriptionResult.Data == null)
            {
                _logger.LogError($"Call {callSession.Id}: Failed to subscribe to modem audio for client stream.");
                await CloseStreamAsync(callSession.Id, WebSocketCloseStatus.InternalServerError, "Audio subscription failed");
                return;
            }

            _logger.LogInformation($"Call {callSession.Id}: Subscribed to modem audio for client stream.");

            try
            {
                await audioSubscriptionResult.Data
                    .TakeUntil(Observable.FromEventPattern(h => token.Register(h), h => { })) // Completes when token is cancelled
                    .ForEachAsync(async audioData =>
                    {
                        if (webSocket.State == WebSocketState.Open && !token.IsCancellationRequested)
                        {
                            await webSocket.SendAsync(new ArraySegment<byte>(audioData), WebSocketMessageType.Binary, true, token);
                        }
                    }, token);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation($"Call {callSession.Id}: Modem to client audio streaming cancelled.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Call {callSession.Id}: Error in modem to client audio streaming.");
                await CloseStreamAsync(callSession.Id, WebSocketCloseStatus.InternalServerError, "Audio streaming error");
            }
            finally
            {
                _logger.LogInformation($"Call {callSession.Id}: Unsubscribing from modem audio for client stream.");
                await _callManager.UnsubscribeFromCallAudio(callSession.Id); // Ensure this is safe to call multiple times or if already disposed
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
                await dtmfSubscriptionResult.Data
                   .TakeUntil(Observable.FromEventPattern(h => token.Register(h), h => { }))
                   .ForEachAsync(async dtmfDigit =>
                   {
                       if (webSocket.State == WebSocketState.Open && !token.IsCancellationRequested)
                       {
                           // Standard practice is to send DTMF as a JSON message or simple text.
                           // Example: {"event": "dtmf", "digit": "1"} or "DTMF:1"
                           string dtmfMessage = $"DTMF:{dtmfDigit}"; // Align with client's expectation
                           var messageBytes = Encoding.UTF8.GetBytes(dtmfMessage);
                           await webSocket.SendAsync(new ArraySegment<byte>(messageBytes), WebSocketMessageType.Text, true, token);
                       }
                   }, token);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation($"Call {callSession.Id}: Modem to client DTMF streaming cancelled.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Call {callSession.Id}: Error in modem to client DTMF streaming.");
            }
            // DTMF unsubscription might happen in CallManager when call ends or if explicitly managed here.
        }


        private async Task HandleClientToModemMessagesAsync(CallSessionData callSession, ClientWebSocket webSocket, CancellationToken token)
        {
            var buffer = new byte[8192]; //Increased buffer size for typical audio packets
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
                        _logger.LogDebug($"Call {callSession.Id}: Received text message from client: {message}");
                        // Process text messages, e.g., DTMF commands from client
                        // Example: Client sends {"type": "dtmf", "digits": "123"}
                        // You'll need a simple parser here or define a clear contract.
                        if (message.StartsWith("DTMF:")) // Simple protocol example
                        {
                            var digits = message.Substring("DTMF:".Length);
                            await _callManager.SendDtmf(callSession.Id, digits);
                        }
                        // Add other commands like mute/unmute if needed via WebSocket
                    }
                    else if (result.MessageType == WebSocketMessageType.Close)
                    {
                        _logger.LogInformation($"Call {callSession.Id}: Client WebSocket closed connection.");
                        await CloseStreamAsync(callSession.Id, WebSocketCloseStatus.NormalClosure, "Client initiated close");
                        break;
                    }
                }
            }
            catch (WebSocketException ex) when (ex.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely || ex.InnerException is OperationCanceledException)
            {
                _logger.LogInformation($"Call {callSession.Id}: WebSocket connection closed prematurely or cancelled for client stream.");
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation($"Call {callSession.Id}: Client to modem message handling cancelled.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Call {callSession.Id}: Error receiving from client WebSocket.");
                await CloseStreamAsync(callSession.Id, WebSocketCloseStatus.InternalServerError, "Receive error");
            }
            finally
            {
                // Ensure cleanup if loop exits for other reasons
                if (webSocket.State == WebSocketState.Open)
                {
                    await CloseStreamAsync(callSession.Id, WebSocketCloseStatus.NormalClosure, "Stream ending");
                }
            }
        }

        public async Task CloseStreamAsync(string callId, WebSocketCloseStatus closeStatus, string reason)
        {
            if (_activeStreams.TryRemove(callId, out var streamInfo))
            {
                _logger.LogInformation($"CallSid {callId}: Closing client WebSocket stream. Reason: {reason}");
                try
                {
                    if (!streamInfo.Cts.IsCancellationRequested)
                    {
                        streamInfo.Cts.Cancel();
                    }
                    if (streamInfo.WebSocket.State == WebSocketState.Open || streamInfo.WebSocket.State == WebSocketState.CloseReceived)
                    {
                        // Give a short timeout for graceful close
                        var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        await streamInfo.WebSocket.CloseAsync(closeStatus, reason, closeCts.Token);
                    }
                }
                catch (OperationCanceledException)
                {
                    _logger.LogWarning($"CallSid {callId}: WebSocket close operation timed out or was cancelled.");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, $"CallSid {callId}: Error during WebSocket explicit close.");
                }
                finally
                {
                    streamInfo.WebSocket.Dispose();
                    streamInfo.Cts.Dispose();
                    _logger.LogInformation($"CallSid {callId}: Client WebSocket stream resources released.");

                    await _callManager.UnsubscribeFromCallAudio(callId);
                    // await _callManager.UnsubscribeFromCallDtmf(callId); // if separate

                    // If the stream is closing, and the call was supposed to be active due to this stream, end the call.
                    var callSession = await _callSessionRepository.GetCallSessionById(callId);
                    if (callSession != null && callSession.Status == CallStatusEnum.CallInProgress && !string.IsNullOrEmpty(callSession.ClientStreamUrl))
                    {
                        // Check if ClientStreamUrl matches the one that initiated this stream logic,
                        // to ensure we are ending the call due to the *correct* stream ending.
                        // (This check is implicitly handled as CloseStreamAsync is called per callId)

                        _logger.LogInformation($"CallSid {callId}: Client stream ended/closed. Instructing modem to hang up the call.");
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
            _logger.LogInformation("Disposing ClientStreamConnectorService. Closing all active streams.");
            var callIds = _activeStreams.Keys.ToList();
            foreach (var callId in callIds)
            {
                // Fire and forget close, or make it synchronous if critical during shutdown
                _ = CloseStreamAsync(callId, WebSocketCloseStatus.NormalClosure, "Service shutting down");
            }
        }
    }
}
