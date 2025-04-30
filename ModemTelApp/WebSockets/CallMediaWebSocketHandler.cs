using MTInfrastructure.Managers.Phone;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Microsoft.VisualBasic;
using System.Reactive.Linq;

namespace ModemTelApp.WebSockets
{
    public class CallMediaWebSocketHandler
    {
        private readonly CallManager _callManager;
        private readonly ILogger<CallMediaWebSocketHandler> _logger;

        public CallMediaWebSocketHandler(CallManager callManager, ILogger<CallMediaWebSocketHandler> logger)
        {  
            _callManager = callManager;
            _logger = logger;
        }

        public async Task HandleWebSocket(HttpContext context, WebSocket webSocket, string callId, string token)
        {
            // Verify the token is valid for this call
            var mediaSessionResult = await _callManager.ValidateMediaToken(callId, token);
            if (!mediaSessionResult.Success || mediaSessionResult.Data == null)
            {
                await CloseWebSocketWithError(webSocket, "Invalid token");
                return;
            }
            

            // Subscribe to audio events for this call
            var audioSubscription = _callManager.SubscribeToCallAudioByData(mediaSessionResult.Data);
            if (!audioSubscription.Success)
            {
                await CloseWebSocketWithError(webSocket, "Failed to subscribe to call audio");
                return;
            }

            // Subscribe to dtmf events for this call
            var callDtmfSubscription = await _callManager.SubscribeToCallDTMFByData(mediaSessionResult.Data);
            if (!callDtmfSubscription.Success)
            {
                await CloseWebSocketWithError(webSocket, "Failed to subscribe to call DTMF");
                return;
            }

            // Set up cancellation
            var cancellationTokenSource = new CancellationTokenSource();
            var cancellationToken = cancellationTokenSource.Token;

            try
            {
                // Start listening for audio from the modem and forward to client
                _ = ForwardAudioToClient(webSocket, audioSubscription.Data, cancellationToken);
                _ = ForwardDtmfToClient(webSocket, callDtmfSubscription.Data, cancellationToken);

                // Process messages from client
                var buffer = new byte[4096];
                WebSocketReceiveResult result;

                do
                {
                    result = await webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);

                    if (result.MessageType == WebSocketMessageType.Text)
                    {
                        // Process command/control messages from client
                        string message = Encoding.UTF8.GetString(buffer, 0, result.Count);
                        await ProcessClientMessage(callId, message);
                    }
                    else if (result.MessageType == WebSocketMessageType.Binary)
                    {
                        // Process audio data from client
                        var audioData = new byte[result.Count];
                        Array.Copy(buffer, audioData, result.Count);

                        await _callManager.SendAudioToCallWithModemImei(mediaSessionResult.Data.ModemIMEI, audioData);
                    }
                }
                while (!result.CloseStatus.HasValue && !cancellationToken.IsCancellationRequested);

                // Client initiated close
                if (result.CloseStatus.HasValue)
                {
                    await webSocket.CloseAsync(result.CloseStatus.Value, result.CloseStatusDescription, CancellationToken.None);
                }
            }
            catch (WebSocketException ex)
            {
                _logger.LogError(ex, "WebSocket error for call {CallId}", callId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing WebSocket for call {CallId}", callId);
                await CloseWebSocketWithError(webSocket, "Internal server error");
            }
            finally
            {
                // Clean up
                cancellationTokenSource.Cancel();
                await _callManager.UnsubscribeFromCallAudio(callId);

                // Dispose WebSocket if still open
                if (webSocket.State == WebSocketState.Open)
                {
                    await webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Session ended", CancellationToken.None);
                }
            }
        }

        private async Task ForwardAudioToClient(WebSocket webSocket, IObservable<byte[]> audioStream, CancellationToken cancellationToken)
        {            
            try
            {
                // Subscribe to audio events and forward to client
                audioStream.Subscribe(
                    async audioData =>
                    {
                        if (webSocket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
                        {
                            await webSocket.SendAsync(
                                new ArraySegment<byte>(audioData),
                                WebSocketMessageType.Binary,
                                true,
                                cancellationToken);
                        }
                    },
                    ex =>
                    {
                        _logger.LogError(ex, "Error in audio stream");
                    },
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error forwarding audio to client");
            }
        }

        private async Task ForwardDtmfToClient(WebSocket webSocket, IObservable<string> dtmfStream, CancellationToken cancellationToken)
        {
            try
            {
                // Subscribe to DTMF events and forward to client
                dtmfStream.Subscribe(
                    async dtmfData =>
                    {
                        if (webSocket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
                        {
                            await webSocket.SendAsync(
                                new ArraySegment<byte>(Encoding.UTF8.GetBytes($"DTMF:{dtmfData}")),
                                WebSocketMessageType.Text,
                                true,
                                cancellationToken);
                        }
                    },
                    ex =>
                    {
                        _logger.LogError(ex, "Error in DTMF stream");
                    },
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error forwarding DTMF to client");
            }
        }

        private async Task ProcessClientMessage(string callId, string message)
        {
            try
            {
                var command = JsonSerializer.Deserialize<WebSocketCommand>(message);
                if (command == null) return;

                switch (command.Type.ToLower())
                {
                    case "dtmf":
                        if (!string.IsNullOrEmpty(command.Digits))
                        {
                            await _callManager.SendDtmf(callId, command.Digits);
                        }
                        break;

                    case "control":
                        if (command.Action == "mute")
                        {
                            await _callManager.MuteCall(callId, true);
                        }
                        else if (command.Action == "unmute")
                        {
                            await _callManager.MuteCall(callId, false);
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing client message: {Message}", message);
            }
        }

        private async Task CloseWebSocketWithError(WebSocket webSocket, string reason)
        {
            if (webSocket.State == WebSocketState.Open)
            {
                var errorMessage = JsonSerializer.Serialize(new { error = reason });
                var errorBytes = Encoding.UTF8.GetBytes(errorMessage);

                await webSocket.SendAsync(
                    new ArraySegment<byte>(errorBytes),
                    WebSocketMessageType.Text,
                    true,
                    CancellationToken.None);

                await webSocket.CloseAsync(
                    WebSocketCloseStatus.PolicyViolation,
                    reason,
                    CancellationToken.None);
            }
        }

        private class WebSocketCommand
        {
            public string Type { get; set; } = string.Empty;
            public string? Digits { get; set; }
            public string? Action { get; set; }
        }
    }
}
