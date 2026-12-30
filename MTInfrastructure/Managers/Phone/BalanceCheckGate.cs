using System.Collections.Concurrent;

namespace MTInfrastructure.Managers.Phone
{
    public class BalanceCheckSession
    {
        private readonly CancellationTokenSource _interrupt = new CancellationTokenSource();
        private readonly TaskCompletionSource _released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public BalanceCheckSession(string imei)
        {
            Imei = imei;
        }

        public string Imei { get; }
        public bool IsNetworkSwitched { get; set; } = false;
        public CancellationToken Interrupted => _interrupt.Token;
        public Task Released => _released.Task;

        public void Interrupt() => _interrupt.Cancel();
        public void Release() => _released.TrySetResult();
    }

    public class BalanceCheckGate
    {
        private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(8);

        private readonly object _lock = new object();
        private readonly Dictionary<string, BalanceCheckSession> _sessions = new Dictionary<string, BalanceCheckSession>();
        private readonly Dictionary<string, int> _uses = new Dictionary<string, int>();

        public BalanceCheckSession? TryStartCheck(string imei)
        {
            lock (_lock)
            {
                if (_sessions.ContainsKey(imei) || HasUses(imei)) return null;
                return _sessions[imei] = new BalanceCheckSession(imei);
            }
        }

        public void EndCheck(BalanceCheckSession session)
        {
            lock (_lock)
            {
                if (_sessions.GetValueOrDefault(session.Imei) == session) _sessions.Remove(session.Imei);
            }
            session.Release();
        }

        public bool TrySwitchNetwork(BalanceCheckSession session)
        {
            lock (_lock)
            {
                if (HasUses(session.Imei) || session.Interrupted.IsCancellationRequested) return false;
                session.IsNetworkSwitched = true;
                return true;
            }
        }

        public bool IsCheckRunning(string imei)
        {
            lock (_lock) return _sessions.ContainsKey(imei);
        }

        public bool IsInUse(string imei)
        {
            lock (_lock) return HasUses(imei);
        }

        public async Task<bool> EnterUse(string imei, bool isEmergency)
        {
            BalanceCheckSession? session;
            lock (_lock)
            {
                session = _sessions.GetValueOrDefault(imei);
                if (session is { IsNetworkSwitched: true } && !isEmergency) return false;
                _uses[imei] = _uses.GetValueOrDefault(imei) + 1;
            }

            if (session != null)
            {
                session.Interrupt();
                await Task.WhenAny(session.Released, Task.Delay(ReleaseTimeout));
            }
            return true;
        }

        public void LeaveUse(string imei)
        {
            lock (_lock)
            {
                if (HasUses(imei)) _uses[imei]--;
            }
        }

        private bool HasUses(string imei)
        {
            return _uses.GetValueOrDefault(imei) > 0;
        }
    }
}
