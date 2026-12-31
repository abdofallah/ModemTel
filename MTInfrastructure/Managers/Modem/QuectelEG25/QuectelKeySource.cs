using MTCore.Entities.Modem;

namespace MTInfrastructure.Managers.Modem.Quectel
{
    public class QuectelKeySource
    {
        private readonly QuectelKeyHelper _helper;
        private readonly Func<string> _getImei;
        private readonly Action<string> _onKey;
        private readonly Action<string> _onWarning;
        private readonly TimeSpan _watchInterval;
        private readonly object _sync = new object();
        private IDisposable? _reading = null;
        private CancellationTokenSource? _watchCts = null;

        public QuectelKeySource(QuectelKeyHelper helper, Func<string> getImei, Action<string> onKey, Action<string> onWarning, TimeSpan? watchInterval = null)
        {
            _helper = helper;
            _getImei = getImei;
            _onKey = onKey;
            _onWarning = onWarning;
            _watchInterval = watchInterval ?? TimeSpan.FromSeconds(5);
        }

        public bool IsUsed => Volatile.Read(ref _reading) != null;

        public void StartCall()
        {
            lock (_sync)
            {
                EndCall();
                string imei = _getImei();
                if (!CanDeliver(_helper.GetStatus(imei))) return;

                _reading = _helper.StartCall(imei, _onKey);
                _watchCts = new CancellationTokenSource();
                var token = _watchCts.Token;
                _ = Task.Run(() => WatchAsync(imei, token));
            }
        }

        public void EndCall()
        {
            lock (_sync)
            {
                _watchCts?.Cancel();
                _watchCts = null;
                _reading?.Dispose();
                _reading = null;
            }
        }

        private static bool CanDeliver((KeyPressStateEnum State, string? Code, string? Problem) status)
        {
            return status.State is KeyPressStateEnum.Available or KeyPressStateEnum.NotRunning || status.Code is "STARTING" or "CANNOT_CHECK";
        }

        private async Task WatchAsync(string imei, CancellationToken cancellationToken)
        {
            try
            {
                using var timer = new PeriodicTimer(_watchInterval);
                do
                {
                    var status = _helper.GetStatus(imei);
                    if (status.State == KeyPressStateEnum.Available || status.Problem == null) continue;

                    _onWarning(status.Problem);
                    return;
                }
                while (await timer.WaitForNextTickAsync(cancellationToken));
            }
            catch (OperationCanceledException) { /* Ignore */ }
        }
    }
}
