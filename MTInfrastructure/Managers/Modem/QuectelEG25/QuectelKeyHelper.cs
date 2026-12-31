using Microsoft.Extensions.Logging;
using MTCore.Entities.Modem;
using MTInfrastructure.Managers.Proxy.DataPath;
using System.Security.Cryptography;

namespace MTInfrastructure.Managers.Modem.Quectel
{
    public class QuectelKeyHelperTimings
    {
        public TimeSpan ReadWait { get; init; } = TimeSpan.FromSeconds(5);
        public TimeSpan Retry { get; init; } = TimeSpan.FromMilliseconds(500);
        public TimeSpan StartPoll { get; init; } = TimeSpan.FromMilliseconds(250);
        public TimeSpan StartLimit { get; init; } = TimeSpan.FromSeconds(5);
        public TimeSpan RestartPause { get; init; } = TimeSpan.FromSeconds(5);
    }

    public class QuectelKeyHelper
    {
        public const string ResourceName = "modemtel-key-helper";

        private const string RemoteFolder = "/run/modemtel-keys";
        private const string RemoteProgram = RemoteFolder + "/modemtel-keys";
        private static readonly TimeSpan ShortCommand = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan LongCommand = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan RecheckLimit = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan EarlyKeys = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan AnswerTolerance = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan Rounding = TimeSpan.FromMilliseconds(2);

        private readonly ILogger _logger;
        private readonly QuectelVoiceBridgeOptions _options;
        private readonly IAdbClient _adb;
        private readonly AdbLink _link;
        private readonly byte[]? _program;
        private readonly QuectelKeyHelperTimings _timings;
        private readonly TimeProvider _time;
        private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);
        private volatile Snapshot _snapshot = new Snapshot(KeyPressStateEnum.NotUsed, null, null, null);
        private volatile bool _hasSeenDevice;
        private volatile string? _device;
        private string? _confirmedDevice = null;
        private long? _startFailedAt = null;

        public QuectelKeyHelper(ILogger logger, QuectelVoiceBridgeOptions options, IAdbClient adb, AdbLink link, byte[]? program = null, QuectelKeyHelperTimings? timings = null, TimeProvider? timeProvider = null)
        {
            _logger = logger;
            _options = options;
            _adb = adb;
            _link = link;
            _program = program ?? ReadProgram();
            _timings = timings ?? new QuectelKeyHelperTimings();
            _time = timeProvider ?? TimeProvider.System;
        }

        public (KeyPressStateEnum State, string? Code, string? Problem) GetStatus(string imei)
        {
            var snapshot = _snapshot;
            if (snapshot.Imei != null && snapshot.Imei != imei) return (KeyPressStateEnum.NotUsed, null, null);
            return (snapshot.State, snapshot.Code, snapshot.Problem);
        }

        public Task EnsureRunningAsync(CancellationToken cancellationToken)
        {
            return RunLocked(true, cancellationToken);
        }

        public async Task RecheckAsync()
        {
            using var limit = new CancellationTokenSource(RecheckLimit);
            await RunLocked(false, limit.Token);
        }

        public IDisposable StartCall(string imei, Action<string> onKey)
        {
            var call = new KeyCall(imei, onKey, _time.GetTimestamp(), _logger);
            if (_options.Enabled) _ = Task.Run(() => ReadKeys(call));
            return call;
        }

        private static byte[]? ReadProgram()
        {
            using var resource = typeof(QuectelKeyHelper).Assembly.GetManifestResourceStream(ResourceName);
            if (resource == null) return null;
            using var memory = new MemoryStream();
            resource.CopyTo(memory);
            return memory.ToArray();
        }

        private async Task RunLocked(bool canReconnect, CancellationToken cancellationToken)
        {
            if (!_options.Enabled) return;

            bool isLocked = false;
            try
            {
                await _lock.WaitAsync(cancellationToken);
                isLocked = true;
                await Ensure(canReconnect, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                if (_hasSeenDevice) SetState(KeyPressStateEnum.Unknown, "CANNOT_CHECK", "Key presses cannot be checked at the moment");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The key press helper of the EG25 failed.");
                SetState(KeyPressStateEnum.Unknown, "CANNOT_CHECK", "Key presses cannot be checked at the moment");
            }
            finally
            {
                if (isLocked) _lock.Release();
            }
        }

        private async Task Ensure(bool canReconnect, CancellationToken cancellationToken)
        {
            string? device = await FindDevice(canReconnect, cancellationToken);
            if (device == null) return;

            var reply = await ReadInfo(device, cancellationToken);
            if (reply == null)
            {
                if (await FindDevice(false, cancellationToken) != device) return;
                if (_startFailedAt is long failedAt && _time.GetElapsedTime(failedAt) < _timings.RestartPause) return;

                SetState(KeyPressStateEnum.Unknown, "STARTING", "The key press helper in the modem is being started", device != _confirmedDevice);
                if (!await StartHelper(device, cancellationToken))
                {
                    if (await FindDevice(false, cancellationToken) == null) return;
                    _startFailedAt = _time.GetTimestamp();
                    _logger.LogWarning("The key press helper of the EG25 did not start. Calls go on without received key presses.");
                    SetState(KeyPressStateEnum.NotRunning, "HELPER_NOT_RUNNING", "The key press helper in the modem is not running, so pressed keys are not received");
                    return;
                }
                _startFailedAt = null;
                reply = await WaitUntilReady(device, cancellationToken);
            }
            if (reply == null)
            {
                SetState(KeyPressStateEnum.Unknown, "CANNOT_CHECK", "Key presses cannot be checked at the moment");
                return;
            }
            SetState(reply);
            if (reply.Imei != null) _confirmedDevice = device;
        }

        private async Task<string?> FindDevice(bool canReconnect, CancellationToken cancellationToken)
        {
            var link = await _link.Find(cancellationToken);
            if (link.DeviceCount > 0) _hasSeenDevice = true;
            if (canReconnect && _hasSeenDevice && link.State is AdbLinkState.Offline or AdbLinkState.NotReady or AdbLinkState.Absent)
            {
                link = await _link.Recover(cancellationToken);
            }

            _device = link.TransportId;
            if (link.State == AdbLinkState.Ready) return link.TransportId;

            if (link.State == AdbLinkState.Several) SetState(KeyPressStateEnum.Unknown, "SEVERAL_MODEMS", "Key presses are not available while more than one EG25 with community firmware is connected", true);
            else if (_hasSeenDevice) SetState(KeyPressStateEnum.Unknown, "CANNOT_CHECK", "Key presses cannot be checked at the moment, because the USB connection to the modem's helper is interrupted");
            else if (link.State == AdbLinkState.AdbFailed) SetState(KeyPressStateEnum.AdbMissing, "ADB_MISSING", "adb could not be used, so key presses are not available on community firmware");
            else SetState(KeyPressStateEnum.NotUsed, null, null);
            return null;
        }

        private async Task<bool> StartHelper(string device, CancellationToken cancellationToken)
        {
            if (_program == null)
            {
                _logger.LogError("The key press helper is missing from this build.");
                return false;
            }

            string hash = Convert.ToHexString(SHA256.HashData(_program)).ToLowerInvariant();
            await Shell(device, LongCommand, $"[ -x {RemoteProgram} ] && {RemoteProgram} stop", cancellationToken);
            if (!await HasProgram(device, hash, cancellationToken) && !await Install(device, hash, cancellationToken)) return false;
            return (await Shell(device, LongCommand, RemoteProgram + " start", cancellationToken)).Contains("started");
        }

        private async Task<bool> Install(string device, string hash, CancellationToken cancellationToken)
        {
            await Shell(device, ShortCommand, $"mkdir -p {RemoteFolder} && chmod 700 {RemoteFolder} && rm -f {RemoteProgram}", cancellationToken);
            string localPath = Path.Combine(Path.GetTempPath(), $"{ResourceName}-{Guid.NewGuid():N}");
            try
            {
                await File.WriteAllBytesAsync(localPath, _program!, cancellationToken);
                await _adb.Run(LongCommand, cancellationToken, "-t", device, "push", localPath, RemoteProgram);
            }
            finally
            {
                File.Delete(localPath);
            }
            await Shell(device, ShortCommand, "chmod 700 " + RemoteProgram, cancellationToken);
            return await HasProgram(device, hash, cancellationToken);
        }

        private async Task<bool> HasProgram(string device, string hash, CancellationToken cancellationToken)
        {
            return (await Shell(device, ShortCommand, "sha256sum " + RemoteProgram, cancellationToken)).Contains(hash, StringComparison.OrdinalIgnoreCase);
        }

        private async Task<QuectelKeyReply?> WaitUntilReady(string device, CancellationToken cancellationToken)
        {
            long from = _time.GetTimestamp();
            while (true)
            {
                var reply = await ReadInfo(device, cancellationToken);
                if (reply is { IsRegistered: true, Imei: not null } || _time.GetElapsedTime(from) >= _timings.StartLimit) return reply;
                await Task.Delay(_timings.StartPoll, cancellationToken);
            }
        }

        private async Task<QuectelKeyReply?> ReadInfo(string device, CancellationToken cancellationToken)
        {
            return QuectelKeyReply.Parse(await Shell(device, ShortCommand, RemoteProgram + " info", cancellationToken));
        }

        private async Task ReadKeys(KeyCall call)
        {
            while (!call.IsOver)
            {
                try
                {
                    if (!await ReadOnce(call)) await Task.Delay(_timings.Retry, call.Token);
                }
                catch (OperationCanceledException) { /* Ignore */ }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Reading key presses from the EG25 failed.");
                    if (!call.IsOver) await Task.Delay(_timings.Retry);
                }
            }
        }

        private async Task<bool> ReadOnce(KeyCall call)
        {
            string? device = _device;
            if (device == null)
            {
                await RunLocked(true, CancellationToken.None).WaitAsync(call.Token);
                device = _device;
                if (device == null) return false;
            }

            long sentAt = _time.GetTimestamp();
            string output = await Shell(device, _timings.ReadWait + ShortCommand, $"{RemoteProgram} read run={call.Run} after={call.After} wait={(int)_timings.ReadWait.TotalMilliseconds}", call.Token);
            var reply = QuectelKeyReply.Parse(output);
            if (reply == null)
            {
                await RunLocked(true, CancellationToken.None).WaitAsync(call.Token);
                return false;
            }

            SetState(reply);
            if (reply.Imei != call.Imei) return false;

            var smallest = _time.GetElapsedTime(call.StartedAt, sentAt) + reply.Waited;
            var largest = _time.GetElapsedTime(call.StartedAt);
            return call.Take(reply, smallest, largest, EarlyKeys, AnswerTolerance);
        }

        private async Task<string> Shell(string device, TimeSpan timeout, string command, CancellationToken cancellationToken)
        {
            return (await _adb.Run(timeout, cancellationToken, "-t", device, "shell", command)).Output;
        }

        private void SetState(QuectelKeyReply reply)
        {
            if (reply.Imei == null) SetState(KeyPressStateEnum.Unknown, "NOT_CONFIRMED", "Received key presses cannot be confirmed, because the modem's helper could not read which modem it runs on", true);
            else if (!reply.IsRegistered) _snapshot = new Snapshot(KeyPressStateEnum.Unknown, "CANNOT_CHECK", "Received key presses cannot be checked at the moment, because the modem's voice service does not answer", reply.Imei);
            else _snapshot = new Snapshot(KeyPressStateEnum.Available, null, null, reply.Imei);
        }

        private void SetState(KeyPressStateEnum state, string? code, string? problem, bool forgetModem = false)
        {
            _snapshot = new Snapshot(state, code, problem, forgetModem ? null : _snapshot.Imei);
        }

        private record Snapshot(KeyPressStateEnum State, string? Code, string? Problem, string? Imei);

        private class KeyCall : IDisposable
        {
            private readonly object _sync = new object();
            private readonly CancellationTokenSource _stop = new CancellationTokenSource();
            private readonly Action<string> _onKey;
            private readonly ILogger _logger;
            private uint? _serial = null;
            private bool _isKnown = false;
            private bool _hasEnded = false;
            private bool _isOver = false;

            public KeyCall(string imei, Action<string> onKey, long startedAt, ILogger logger)
            {
                Imei = imei;
                StartedAt = startedAt;
                Token = _stop.Token;
                _onKey = onKey;
                _logger = logger;
            }

            public string Imei { get; }
            public long StartedAt { get; }
            public CancellationToken Token { get; }
            public string Run { get; private set; } = "0";
            public uint After { get; private set; } = 0;
            public bool IsOver => Token.IsCancellationRequested;

            public bool Take(QuectelKeyReply reply, TimeSpan smallestAge, TimeSpan largestAge, TimeSpan early, TimeSpan tolerance)
            {
                if (reply.Run != Run)
                {
                    Run = reply.Run;
                    After = 0;
                    _serial = null;
                    _hasEnded = false;
                }
                else if (_serial != null && reply.Overflow > After)
                {
                    _logger.LogWarning("Some received key presses of the EG25 were lost.");
                    After = reply.Overflow;
                }

                var current = reply.Calls.FirstOrDefault(c => c.Serial == _serial);
                if (current?.Ended != null) _hasEnded = true;
                if (current == null && !_hasEnded) _serial = null;

                if (_serial == null)
                {
                    var found = reply.Calls.LastOrDefault(c => (c.Ended == null || c.Ended + Rounding <= smallestAge) && (!c.IsKnown || c.Answered >= smallestAge - tolerance));
                    if (found == null) return false;
                    _serial = found.Serial;
                    _isKnown = found.IsKnown;
                }

                var oldest = _isKnown ? largestAge + early : smallestAge;
                foreach (var key in reply.Keys.Where(k => k.Number > After))
                {
                    if (key.Serial == _serial && key.Age <= oldest) Report(key.Digit);
                    After = key.Number;
                }
                return true;
            }

            public void Dispose()
            {
                lock (_sync)
                {
                    if (_isOver) return;
                    _isOver = true;
                }
                _ = _stop.CancelAsync();
            }

            private void Report(char digit)
            {
                lock (_sync)
                {
                    if (_isOver) return;
                    try
                    {
                        _onKey(digit.ToString());
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "A received key press could not be handled.");
                    }
                }
            }
        }
    }
}
