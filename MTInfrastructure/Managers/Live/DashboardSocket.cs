using System.Net.WebSockets;

namespace MTInfrastructure.Managers.Live
{
    public static class DashboardSocket
    {
        public const int CloseSessionInvalid = 4401;
        public const int CloseNotAdmin = 4403;

        public static readonly TimeSpan SessionCheckInterval = TimeSpan.FromSeconds(30);
        public static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);
        public static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);

        public static async Task SendAsync(WebSocket socket, ReadOnlyMemory<byte> message, WebSocketMessageType type, CancellationToken cancellationToken)
        {
            using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            sendCts.CancelAfter(SendTimeout);
            await socket.SendAsync(message, type, true, sendCts.Token);
        }

        public static async Task WatchSessionAsync(TimeSpan interval, Func<Task<int>> getSessionCloseCode, Action<int> requestClose, CancellationToken cancellationToken)
        {
            try
            {
                using var timer = new PeriodicTimer(interval);
                while (await timer.WaitForNextTickAsync(cancellationToken))
                {
                    int closeCode = await getSessionCloseCode();
                    if (closeCode == 0) continue;

                    requestClose(closeCode);
                    return;
                }
            }
            catch (OperationCanceledException) { /* Ignore */ }
            catch (Exception)
            {
                requestClose((int)WebSocketCloseStatus.InternalServerError);
            }
        }

        public static async Task CloseAsync(WebSocket socket, int closeCode)
        {
            try
            {
                using var cts = new CancellationTokenSource(CloseTimeout);
                await socket.CloseOutputAsync((WebSocketCloseStatus)closeCode, null, cts.Token);
            }
            catch (OperationCanceledException) { /* Ignore */ }
            catch (WebSocketException) { /* Ignore */ }
        }
    }
}
