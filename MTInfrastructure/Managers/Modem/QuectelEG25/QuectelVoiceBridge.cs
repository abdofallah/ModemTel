using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Text.RegularExpressions;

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

        private static readonly Regex CommunityDevice = new Regex(@"^community_fw\s+device\b.*\btransport_id:(\d+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);

        private readonly ILogger _logger;
        private readonly QuectelVoiceBridgeOptions _options;
        private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);

        public QuectelVoiceBridge(ILogger logger, QuectelVoiceBridgeOptions options)
        {
            _logger = logger;
            _options = options;
        }

        public async Task<bool> EnsureRunningAsync(int sampleRate)
        {
            if (!_options.Enabled) return true;

            await _lock.WaitAsync();
            try
            {
                var (listed, devices) = await RunAdbAsync(10000, "devices", "-l");
                if (!listed)
                {
                    _logger.LogWarning("EG25 voice bridge: could not run adb. Calls are silent on community firmware without it. Set QuectelVoiceBridge:AdbPath in appsettings.json.");
                    return false;
                }

                bool allRunning = true;
                foreach (Match device in CommunityDevice.Matches(devices))
                {
                    allRunning &= await EnsureDeviceAsync(device.Groups[1].Value, sampleRate);
                }
                return allRunning;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "EG25 voice bridge failed.");
                return false;
            }
            finally
            {
                _lock.Release();
            }
        }

        private async Task<bool> EnsureDeviceAsync(string transportId, int sampleRate)
        {
            var (_, status) = await RunAdbAsync(5000, "-t", transportId, "shell", $"{RemotePath} status");
            if (status.Contains("running pid="))
            {
                if (status.Contains($"rate={sampleRate} version={HelperVersion}")) return true;
                await RunAdbAsync(10000, "-t", transportId, "shell", $"{RemotePath} stop");
            }

            var (_, version) = await RunAdbAsync(5000, "-t", transportId, "shell", $"{RemotePath} version");
            if (version.Trim() != HelperVersion && !await InstallAsync(transportId)) return false;

            var (_, started) = await RunAdbAsync(10000, "-t", transportId, "shell", $"{RemotePath} start both {sampleRate}");
            bool success = started.Contains("started rate=");
            if (success) _logger.LogInformation($"EG25 voice bridge {started.Trim()}");
            else _logger.LogError($"EG25 voice bridge did not start: {started.Trim()}");
            return success;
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

        private async Task<(bool success, string output)> RunAdbAsync(int timeoutMs, params string[] arguments)
        {
            var info = new ProcessStartInfo(_options.AdbPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var argument in arguments) info.ArgumentList.Add(argument);

            using var process = new Process { StartInfo = info };
            try
            {
                process.Start();
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                return (false, ex.Message);
            }

            using var timeout = new CancellationTokenSource(timeoutMs);
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var error = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                return (process.ExitCode == 0, await output + await error);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                return (false, "adb timed out");
            }
        }
    }
}
