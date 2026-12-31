using Microsoft.Extensions.Logging;
using MTCore.Entities.Phone.Call;
using MTInfrastructure.Managers.Audio;
using MTInfrastructure.Repositories.Phone;
using System.Net.WebSockets;
using System.Text.Json;

namespace MTInfrastructure.Managers.Live
{
    public class CallListenManager
    {
        public const int MaxListeners = 5;
        public const int CloseCallNotFound = 4404;
        public const int CloseNotListenable = 4409;
        public const int CloseTooManyListeners = 4429;

        private readonly CallAudioManager _callAudioManager;
        private readonly Func<string, Task<CallSessionData?>> _loadCall;
        private readonly Func<string, string, Task> _addCallLog;
        private readonly ILogger<CallListenManager> _logger;
        private readonly TimeSpan _sessionCheckInterval;
        private readonly Dictionary<string, int> _listenerCounts = new Dictionary<string, int>();

        public CallListenManager(
            CallAudioManager callAudioManager,
            Func<string, Task<CallSessionData?>> loadCall,
            Func<string, string, Task> addCallLog,
            ILogger<CallListenManager> logger,
            TimeSpan? sessionCheckInterval = null)
        {
            _callAudioManager = callAudioManager;
            _loadCall = loadCall;
            _addCallLog = addCallLog;
            _logger = logger;
            _sessionCheckInterval = sessionCheckInterval ?? DashboardSocket.SessionCheckInterval;
        }

        public static CallListenStateEnum GetListenState(CallStatusEnum status)
        {
            if (status == CallStatusEnum.CallInProgress) return CallListenStateEnum.Available;
            return CallSessionRepository.ActiveStatuses.Contains(status) ? CallListenStateEnum.NotAnswered : CallListenStateEnum.Ended;
        }

        public async Task RunConnectionAsync(WebSocket socket, string callId, string userEmail, Func<Task<int>> getSessionCloseCode, CancellationToken cancellationToken)
        {
            int sessionCloseCode = await getSessionCloseCode();
            if (sessionCloseCode != 0)
            {
                await DashboardSocket.CloseAsync(socket, sessionCloseCode);
                return;
            }

            var call = await _loadCall(callId);
            if (call == null)
            {
                await DashboardSocket.CloseAsync(socket, CloseCallNotFound);
                return;
            }

            var tap = _callAudioManager.GetTap(callId);
            if (tap == null || GetListenState(call.Status) != CallListenStateEnum.Available)
            {
                await DashboardSocket.CloseAsync(socket, CloseNotListenable);
                return;
            }

            if (!TryTakePlace(callId))
            {
                await DashboardSocket.CloseAsync(socket, CloseTooManyListeners);
                return;
            }

            try
            {
                await ListenAsync(socket, callId, userEmail, tap, getSessionCloseCode, cancellationToken);
            }
            finally
            {
                FreePlace(callId);
            }
        }

        private async Task ListenAsync(WebSocket socket, string callId, string userEmail, CallAudioTap tap, Func<Task<int>> getSessionCloseCode, CancellationToken cancellationToken)
        {
            var listener = new CallListener();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task receiveTask = DiscardReceivedAsync(socket, listener, cts.Token);
            Task sessionTask = DashboardSocket.WatchSessionAsync(_sessionCheckInterval, getSessionCloseCode, listener.RequestClose, cts.Token);
            await AddCallLog(callId, $"{userEmail} started listening to the call");

            try
            {
                await SendJsonAsync(socket, new { type = "started", callId, sampleRate = tap.SampleRate, format = "pcm_s16le", sides = new[] { "remote", "app" } }, cts.Token);
                if (!tap.TryAddSink(listener)) listener.Complete();

                await foreach (var frame in listener.Frames.ReadAllAsync(cts.Token))
                {
                    if (listener.CloseCode != 0) break;
                    await DashboardSocket.SendAsync(socket, listener.Encode(0, frame), WebSocketMessageType.Binary, cts.Token);
                    await DashboardSocket.SendAsync(socket, listener.Encode(1, frame), WebSocketMessageType.Binary, cts.Token);
                }

                if (listener.CloseCode == 0) await SendJsonAsync(socket, new { type = "ended" }, cts.Token);
                await DashboardSocket.CloseAsync(socket, listener.CloseCode == 0 ? (int)WebSocketCloseStatus.NormalClosure : listener.CloseCode);
                await Task.WhenAny(receiveTask, Task.Delay(DashboardSocket.CloseTimeout, cts.Token));
            }
            catch (OperationCanceledException) { /* Ignore */ }
            catch (WebSocketException) { /* Ignore */ }
            catch (IOException) { /* Ignore */ }
            finally
            {
                tap.RemoveSink(listener);
                cts.Cancel();
                await Task.WhenAll(receiveTask, sessionTask);
                await AddCallLog(callId, $"{userEmail} stopped listening to the call");
            }
        }

        private bool TryTakePlace(string callId)
        {
            lock (_listenerCounts)
            {
                int count = _listenerCounts.GetValueOrDefault(callId);
                if (count >= MaxListeners) return false;

                _listenerCounts[callId] = count + 1;
                return true;
            }
        }

        private void FreePlace(string callId)
        {
            lock (_listenerCounts)
            {
                if (--_listenerCounts[callId] == 0) _listenerCounts.Remove(callId);
            }
        }

        private async Task AddCallLog(string callId, string text)
        {
            try
            {
                await _addCallLog(callId, text);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Call {callId}: could not write to the call log.");
            }
        }

        private static Task SendJsonAsync(WebSocket socket, object message, CancellationToken cancellationToken)
        {
            return DashboardSocket.SendAsync(socket, JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, cancellationToken);
        }

        private static async Task DiscardReceivedAsync(WebSocket socket, CallListener listener, CancellationToken cancellationToken)
        {
            var buffer = new byte[1024];
            try
            {
                while ((await socket.ReceiveAsync(buffer, cancellationToken)).MessageType != WebSocketMessageType.Close) { }
            }
            catch (OperationCanceledException) { /* Ignore */ }
            catch (WebSocketException) { /* Ignore */ }
            catch (IOException) { /* Ignore */ }
            catch (ObjectDisposedException) { /* Ignore */ }

            listener.RequestClose((int)WebSocketCloseStatus.NormalClosure);
        }
    }
}
