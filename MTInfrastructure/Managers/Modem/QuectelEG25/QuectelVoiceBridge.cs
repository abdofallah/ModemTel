using Microsoft.Extensions.Logging;
using MTCore.Entities.Modem;
using MTInfrastructure.Managers.Proxy.DataPath;

namespace MTInfrastructure.Managers.Modem.Quectel
{
    public class QuectelVoiceBridgeOptions
    {
        public bool Enabled { get; set; } = true;
        public string AdbPath { get; set; } = "adb";
    }

    public class QuectelVoiceBridge
    {
        private const string ResourceName = "modemtel-voice-bridge";
        private const string RemotePath = "/run/modemtel-voice-bridge";
        private const string HelperVersion = "1.1.0";
        private static readonly TimeSpan RecheckLimit = TimeSpan.FromSeconds(20);

        private readonly ILogger _logger;
        private readonly QuectelVoiceBridgeOptions _options;
        private readonly IAdbClient _adb;
        private readonly AdbLink _link;
        private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);
        private volatile VoiceHelperStateEnum _state = VoiceHelperStateEnum.NotUsed;
        private volatile bool _hasSeenDevice;
        private volatile int _sampleRate;

        public QuectelVoiceBridge(ILogger logger, QuectelVoiceBridgeOptions options, IAdbClient adb, AdbLink link)
        {
            _logger = logger;
            _options = options;
            _adb = adb;
            _link = link;
        }

        public bool IsLinkLost => _link.IsLost;
        public VoiceHelperStateEnum State => IsLinkLost && _state is (VoiceHelperStateEnum.Running or VoiceHelperStateEnum.NotRunning) ? VoiceHelperStateEnum.Unknown : _state;

        public event Action? OnLinkLost
        {
            add => _link.OnLost += value;
            remove => _link.OnLost -= value;
        }

        public event Action<TimeSpan>? OnLinkBack
        {
            add => _link.OnBack += value;
            remove => _link.OnBack -= value;
        }

        public async Task<bool> WatchLinkAsync(bool isInCall)
        {
            if (!_options.Enabled || !_hasSeenDevice) return false;

            bool wasLost = IsLinkLost;
            using var limit = new CancellationTokenSource(RecheckLimit);
            try
            {
                await _link.Find(limit.Token);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            return IsLinkLost ? !isInCall : wasLost;
        }

        public static string? GetWarning(VoiceHelperStateEnum state)
        {
            return state switch
            {
                VoiceHelperStateEnum.Unknown => "The voice helper in the modem cannot be checked at the moment",
                VoiceHelperStateEnum.NotRunning => "The voice helper in the modem is not running, so calls may have no sound",
                VoiceHelperStateEnum.AdbMissing => "adb could not be used, so the voice helper in the modem cannot be checked",
                _ => null
            };
        }

        public async Task<VoiceHelperStateEnum> EnsureRunningAsync(int sampleRate, TimeSpan? maxWait = null)
        {
            if (!_options.Enabled) return VoiceHelperStateEnum.NotUsed;

            _sampleRate = sampleRate;
            var wait = maxWait ?? Timeout.InfiniteTimeSpan;
            var limit = new CancellationTokenSource(wait);
            var check = RunLocked(() => EnsureAsync(sampleRate, limit.Token), limit.Token);
            try
            {
                return await check.WaitAsync(wait);
            }
            catch (TimeoutException)
            {
                limit.Cancel();
                return VoiceHelperStateEnum.Unknown;
            }
        }

        public async Task RecheckAsync(bool isInCall)
        {
            if (!isInCall)
            {
                if (_hasSeenDevice) await EnsureRunningAsync(_sampleRate);
                return;
            }

            if (_state is not (VoiceHelperStateEnum.Unknown or VoiceHelperStateEnum.NotRunning)) return;

            using var limit = new CancellationTokenSource(RecheckLimit);
            await RunLocked(() => ReadStateAsync(limit.Token), limit.Token);
        }

        private async Task<VoiceHelperStateEnum> RunLocked(Func<Task<VoiceHelperStateEnum>> check, CancellationToken cancellationToken)
        {
            bool isLocked = false;
            try
            {
                await _lock.WaitAsync(cancellationToken);
                isLocked = true;
                _state = await check();
            }
            catch (OperationCanceledException)
            {
                if (_hasSeenDevice) _state = VoiceHelperStateEnum.Unknown;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "EG25 voice bridge failed.");
                _state = VoiceHelperStateEnum.Unknown;
            }
            finally
            {
                if (isLocked) _lock.Release();
            }
            return _state;
        }

        private async Task<VoiceHelperStateEnum> EnsureAsync(int sampleRate, CancellationToken cancellationToken)
        {
            var link = await FindAsync(cancellationToken);
            if (_hasSeenDevice && (link.State is AdbLinkState.Offline or AdbLinkState.NotReady or AdbLinkState.Absent))
            {
                link = await _link.Recover(cancellationToken);
            }
            if (GetLinkProblem(link) is { } problem) return problem;

            bool areRunning = true;
            foreach (string transportId in link.ReadyTransportIds) areRunning &= await EnsureDeviceAsync(transportId, sampleRate, cancellationToken);
            return GetState(link, areRunning);
        }

        private async Task<VoiceHelperStateEnum> ReadStateAsync(CancellationToken cancellationToken)
        {
            var link = await FindAsync(cancellationToken);
            if (GetLinkProblem(link) is { } problem) return problem;

            bool areRunning = true;
            foreach (string transportId in link.ReadyTransportIds) areRunning &= IsRunning(await ReadStatusAsync(transportId, cancellationToken), _sampleRate);
            return GetState(link, areRunning);
        }

        private async Task<AdbLinkResult> FindAsync(CancellationToken cancellationToken)
        {
            var link = await _link.Find(cancellationToken);
            if (link.DeviceCount > 0) _hasSeenDevice = true;
            return link;
        }

        private VoiceHelperStateEnum? GetLinkProblem(AdbLinkResult link)
        {
            if (link.ReadyTransportIds.Count > 0) return null;
            if (_hasSeenDevice)
            {
                _logger.LogWarning($"The EG25 voice helper cannot be checked. adb state of the modem: {link.State}.");
                return VoiceHelperStateEnum.Unknown;
            }
            if (link.State != AdbLinkState.AdbFailed) return VoiceHelperStateEnum.NotUsed;

            _logger.LogWarning("EG25 voice bridge: could not run adb. Calls are silent on community firmware without it. Set QuectelVoiceBridge:AdbPath in appsettings.json.");
            return VoiceHelperStateEnum.AdbMissing;
        }

        private static VoiceHelperStateEnum GetState(AdbLinkResult link, bool areRunning)
        {
            if (!areRunning) return VoiceHelperStateEnum.NotRunning;
            return link.ReadyTransportIds.Count < link.DeviceCount ? VoiceHelperStateEnum.Unknown : VoiceHelperStateEnum.Running;
        }

        private async Task<bool> EnsureDeviceAsync(string transportId, int sampleRate, CancellationToken cancellationToken)
        {
            string status = await ReadStatusAsync(transportId, cancellationToken);
            if (IsRunning(status, sampleRate)) return true;

            cancellationToken.ThrowIfCancellationRequested();
            if (status.Contains("running pid=")) await RunAdbAsync(10000, "-t", transportId, "shell", $"{RemotePath} stop");

            var (_, version) = await RunAdbAsync(5000, "-t", transportId, "shell", $"{RemotePath} version");
            if (version.Trim() != HelperVersion && !await InstallAsync(transportId)) return false;

            var (_, started) = await RunAdbAsync(10000, "-t", transportId, "shell", $"{RemotePath} start both {sampleRate}");
            bool success = started.Contains("started rate=");
            if (success) _logger.LogInformation($"EG25 voice bridge {started.Trim()}");
            else _logger.LogError($"EG25 voice bridge did not start: {started.Trim()}");
            return success;
        }

        private async Task<string> ReadStatusAsync(string transportId, CancellationToken cancellationToken)
        {
            return (await _adb.Run(TimeSpan.FromSeconds(5), cancellationToken, "-t", transportId, "shell", $"{RemotePath} status")).Output;
        }

        private static bool IsRunning(string status, int sampleRate)
        {
            return status.Contains("running pid=") && status.Contains($"rate={sampleRate} version={HelperVersion}");
        }

        private async Task<bool> InstallAsync(string transportId)
        {
            string localPath = Path.Combine(Path.GetTempPath(), $"{ResourceName}-{Guid.NewGuid():N}");
            try
            {
                using (var resource = typeof(QuectelVoiceBridge).Assembly.GetManifestResourceStream(ResourceName))
                {
                    if (resource == null)
                    {
                        _logger.LogError("EG25 voice bridge binary is missing from this build.");
                        return false;
                    }
                    using var file = File.Create(localPath);
                    await resource.CopyToAsync(file);
                }

                var (pushed, output) = await RunAdbAsync(15000, "-t", transportId, "push", localPath, RemotePath);
                if (!pushed)
                {
                    _logger.LogError($"EG25 voice bridge could not be copied: {output.Trim()}");
                    return false;
                }
                await RunAdbAsync(5000, "-t", transportId, "shell", $"chmod 755 {RemotePath}");
                return true;
            }
            finally
            {
                File.Delete(localPath);
            }
        }

        private Task<(bool Success, string Output)> RunAdbAsync(int timeoutMs, params string[] arguments)
        {
            return _adb.Run(TimeSpan.FromMilliseconds(timeoutMs), CancellationToken.None, arguments);
        }
    }
}
