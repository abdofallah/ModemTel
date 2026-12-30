using MTCore.Models.Modem;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;

namespace MTInfrastructure.Managers.Live
{
    public class LiveEventsManager
    {
        public const int CloseSessionInvalid = 4401;
        public const int CloseNotAdmin = 4403;
        public const int CloseTooSlow = 4408;

        private const int MaxQueuedMessages = 500;
        private const int MaxClientMessageBytes = 4096;
        private const int MaxLogSubscriptions = 50;
        private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        private readonly ConcurrentDictionary<Guid, LiveConnection> _connections = new ConcurrentDictionary<Guid, LiveConnection>();
        private readonly TimeSpan _sessionCheckInterval;

        public LiveEventsManager(TimeSpan? sessionCheckInterval = null)
        {
            _sessionCheckInterval = sessionCheckInterval ?? TimeSpan.FromSeconds(30);
        }

        public bool HasConnections => !_connections.IsEmpty;

        public bool HasLogSubscribers(string imei)
        {
            return _connections.Values.Any(c => c.LogSubscriptions.ContainsKey(imei));
        }

        public void Publish(string type, object data)
        {
            if (_connections.IsEmpty) return;

            byte[] message = Serialize(type, data);
            foreach (var connection in _connections.Values)
            {
                connection.Enqueue(message);
            }
        }

        public void PublishModemLog(string imei, ModemLogModel log)
        {
            if (!HasLogSubscribers(imei)) return;

            byte[] message = Serialize("modem.log", new { imei, log });
            foreach (var connection in _connections.Values)
            {
                if (connection.LogSubscriptions.ContainsKey(imei)) connection.Enqueue(message);
            }
        }

        public async Task RunConnectionAsync(WebSocket socket, string appVersion, Func<Task<int>> getSessionCloseCode, CancellationToken cancellationToken)
        {
            int sessionCloseCode = await getSessionCloseCode();
            if (sessionCloseCode != 0)
            {
                await CloseSocketAsync(socket, sessionCloseCode);
                return;
            }

            var connection = new LiveConnection();
            connection.Enqueue(Serialize("hello", new { appVersion }));
            _connections[connection.Id] = connection;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task receiveTask = ReceiveAsync(socket, connection, cts.Token);
            Task sessionTask = WatchSessionAsync(connection, getSessionCloseCode, cts.Token);

            try
            {
                await SendQueuedAsync(socket, connection, cts.Token);
                await CloseSocketAsync(socket, connection.CloseCode);
                await Task.WhenAny(receiveTask, Task.Delay(CloseTimeout, cts.Token));
            }
            catch (OperationCanceledException) { /* Ignore */ }
            catch (WebSocketException) { /* Ignore */ }
            finally
            {
                _connections.TryRemove(connection.Id, out _);
                cts.Cancel();
                await Task.WhenAll(receiveTask, sessionTask);
            }
        }

        private static async Task SendQueuedAsync(WebSocket socket, LiveConnection connection, CancellationToken cancellationToken)
        {
            await foreach (var message in connection.Queue.Reader.ReadAllAsync(cancellationToken))
            {
                using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                sendCts.CancelAfter(SendTimeout);
                await socket.SendAsync(message, WebSocketMessageType.Text, true, sendCts.Token);
            }
        }

        private static async Task ReceiveAsync(WebSocket socket, LiveConnection connection, CancellationToken cancellationToken)
        {
            var buffer = new byte[MaxClientMessageBytes];
            int length = 0;
            try
            {
                while (true)
                {
                    var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), cancellationToken);
                    if (result.MessageType == WebSocketMessageType.Close) break;

                    length += result.Count;
                    if (!result.EndOfMessage)
                    {
                        if (length < buffer.Length) continue;
                        connection.RequestClose((int)WebSocketCloseStatus.MessageTooBig);
                        return;
                    }

                    if (result.MessageType == WebSocketMessageType.Text) HandleClientMessage(connection, buffer.AsMemory(0, length));
                    length = 0;
                }
            }
            catch (OperationCanceledException) { /* Ignore */ }
            catch (WebSocketException) { /* Ignore */ }
            catch (ObjectDisposedException) { /* Ignore */ }

            connection.RequestClose((int)WebSocketCloseStatus.NormalClosure);
        }

        private static void HandleClientMessage(LiveConnection connection, ReadOnlyMemory<byte> message)
        {
            try
            {
                var request = JsonSerializer.Deserialize<ClientMessage>(message.Span, JsonOptions);
                if (string.IsNullOrEmpty(request?.Imei)) return;

                if (request.Type == "logs.subscribe" && connection.LogSubscriptions.Count < MaxLogSubscriptions)
                {
                    connection.LogSubscriptions[request.Imei] = true;
                }
                else if (request.Type == "logs.unsubscribe")
                {
                    connection.LogSubscriptions.TryRemove(request.Imei, out _);
                }
            }
            catch (JsonException) { /* Ignore */ }
        }

        private async Task WatchSessionAsync(LiveConnection connection, Func<Task<int>> getSessionCloseCode, CancellationToken cancellationToken)
        {
            try
            {
                using var timer = new PeriodicTimer(_sessionCheckInterval);
                while (await timer.WaitForNextTickAsync(cancellationToken))
                {
                    int closeCode = await getSessionCloseCode();
                    if (closeCode == 0) continue;

                    connection.RequestClose(closeCode);
                    return;
                }
            }
            catch (OperationCanceledException) { /* Ignore */ }
            catch (Exception)
            {
                connection.RequestClose((int)WebSocketCloseStatus.InternalServerError);
            }
        }

        private static async Task CloseSocketAsync(WebSocket socket, int closeCode)
        {
            try
            {
                using var cts = new CancellationTokenSource(CloseTimeout);
                await socket.CloseOutputAsync((WebSocketCloseStatus)closeCode, null, cts.Token);
            }
            catch (OperationCanceledException) { /* Ignore */ }
            catch (WebSocketException) { /* Ignore */ }
        }

        private static byte[] Serialize(string type, object data)
        {
            return JsonSerializer.SerializeToUtf8Bytes(new { type, timestamp = DateTime.UtcNow, data }, JsonOptions);
        }

        private class ClientMessage
        {
            public string? Type { get; set; }
            public string? Imei { get; set; }
        }

        private class LiveConnection
        {
            private int _closeCode;

            public Guid Id { get; } = Guid.NewGuid();
            public ConcurrentDictionary<string, bool> LogSubscriptions { get; } = new ConcurrentDictionary<string, bool>();
            public Channel<byte[]> Queue { get; } = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(MaxQueuedMessages) { SingleReader = true });
            public int CloseCode => _closeCode;

            public void Enqueue(byte[] message)
            {
                if (!Queue.Writer.TryWrite(message)) RequestClose(CloseTooSlow);
            }

            public void RequestClose(int closeCode)
            {
                if (Interlocked.CompareExchange(ref _closeCode, closeCode, 0) == 0) Queue.Writer.TryComplete();
            }
        }
    }
}
