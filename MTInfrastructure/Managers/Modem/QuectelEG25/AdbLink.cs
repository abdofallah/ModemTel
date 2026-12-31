using Microsoft.Extensions.Logging;
using MTInfrastructure.Managers.Proxy.DataPath;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Managers.Modem.Quectel
{
    public enum AdbLinkState
    {
        Ready,
        Offline,
        NotReady,
        Absent,
        Several,
        AdbFailed
    }

    public record AdbLinkResult(AdbLinkState State, string? TransportId, IReadOnlyList<string> ReadyTransportIds, int DeviceCount);

    public class AdbLinkTimings
    {
        public TimeSpan Command { get; init; } = TimeSpan.FromSeconds(10);
        public TimeSpan Watch { get; init; } = TimeSpan.FromSeconds(5);
        public TimeSpan Poll { get; init; } = TimeSpan.FromMilliseconds(500);
        public TimeSpan PauseAfterFailure { get; init; } = TimeSpan.FromSeconds(15);
    }

    public class AdbLink
    {
        private const string DeviceName = "community_fw";
        private const int MaxReconnects = 3;
        private static readonly Regex Device = new Regex(@"^community_fw[ \t]+(\S+)(?:.*\btransport_id:(\d+))?", RegexOptions.Multiline | RegexOptions.IgnoreCase);

        private readonly IAdbClient _adb;
        private readonly ILogger _logger;
        private readonly AdbLinkTimings _timings;
        private readonly TimeProvider _timeProvider;
        private readonly object _sync = new object();
        private Task<AdbLinkResult>? _recovery = null;
        private long? _failedAt = null;
        private readonly object _stateSync = new object();
        private bool _hasBeenReady = false;
        private long? _lostAt = null;

        public AdbLink(IAdbClient adb, ILogger logger, AdbLinkTimings? timings = null, TimeProvider? timeProvider = null)
        {
            _adb = adb;
            _logger = logger;
            _timings = timings ?? new AdbLinkTimings();
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        public Func<TimeSpan, Task> Delay { get; init; } = Task.Delay;

        public event Action? OnLost;
        public event Action<TimeSpan>? OnBack;

        public bool IsLost
        {
            get { lock (_stateSync) return _lostAt != null; }
        }

        public async Task<AdbLinkResult> Find(CancellationToken cancellationToken)
        {
            var (isListed, output) = await _adb.Run(_timings.Command, cancellationToken, "devices", "-l");
            if (!isListed) return new AdbLinkResult(AdbLinkState.AdbFailed, null, Array.Empty<string>(), 0);

            var devices = Device.Matches(output).Select(m => (State: m.Groups[1].Value, TransportId: m.Groups[2].Value)).ToList();
            var ready = devices.Where(d => d.State == "device" && d.TransportId.Length > 0).Select(d => d.TransportId).ToList();
            var state = devices.Count switch
            {
                0 => AdbLinkState.Absent,
                > 1 => AdbLinkState.Several,
                _ when ready.Count == 1 => AdbLinkState.Ready,
                _ when devices[0].State == "offline" => AdbLinkState.Offline,
                _ => AdbLinkState.NotReady
            };
            UpdateLost(state);
            return new AdbLinkResult(state, state == AdbLinkState.Ready ? ready[0] : null, ready, devices.Count);
        }

        private void UpdateLost(AdbLinkState state)
        {
            bool isLost = false;
            TimeSpan? lostFor = null;
            lock (_stateSync)
            {
                if (state == AdbLinkState.Ready)
                {
                    _hasBeenReady = true;
                    if (_lostAt is long lostAt) lostFor = _timeProvider.GetElapsedTime(lostAt);
                    _lostAt = null;
                }
                else if (_hasBeenReady && _lostAt == null && state is (AdbLinkState.Offline or AdbLinkState.NotReady or AdbLinkState.Absent))
                {
                    isLost = true;
                    _lostAt = _timeProvider.GetTimestamp();
                }
            }

            if (isLost) OnLost?.Invoke();
            if (lostFor != null) OnBack?.Invoke(lostFor.Value);
        }

        public Task<AdbLinkResult> Recover(CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                if (_recovery is not { IsCompleted: false })
                {
                    if (_failedAt is long failedAt && _timeProvider.GetElapsedTime(failedAt) < _timings.PauseAfterFailure) return Find(cancellationToken);
                    _recovery = Task.Run(RunRecovery);
                }
                return _recovery.WaitAsync(cancellationToken);
            }
        }

        private async Task<AdbLinkResult> RunRecovery()
        {
            _failedAt = null;
            int reconnects = 0;
            var link = await Find(CancellationToken.None);
            for (int round = 0; round < MaxReconnects && CanChange(link); round++)
            {
                if (link.State == AdbLinkState.Offline)
                {
                    reconnects++;
                    _logger.LogWarning($"The EG25 is offline in adb. Reconnecting it, try {reconnects} of {MaxReconnects}.");
                    await _adb.Run(_timings.Command, CancellationToken.None, "-s", DeviceName, "reconnect");
                }
                link = await Watch();
            }

            if (link.State == AdbLinkState.Ready)
            {
                if (reconnects > 0) _logger.LogInformation("The EG25 is back in adb.");
                return link;
            }

            if (reconnects > 0) _failedAt = _timeProvider.GetTimestamp();
            _logger.LogWarning($"The EG25 did not come back in adb. State: {link.State}, reconnects sent: {reconnects}.");
            return link;
        }

        private async Task<AdbLinkResult> Watch()
        {
            int polls = Math.Max(1, (int)(_timings.Watch / _timings.Poll));
            AdbLinkResult link;
            do
            {
                await Delay(_timings.Poll);
                link = await Find(CancellationToken.None);
            }
            while (--polls > 0 && CanChange(link));
            return link;
        }

        private static bool CanChange(AdbLinkResult link)
        {
            return link.State is AdbLinkState.Offline or AdbLinkState.NotReady or AdbLinkState.Absent;
        }
    }
}
