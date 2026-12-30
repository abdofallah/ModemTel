using Microsoft.Extensions.Logging;
using MTCore.Entities.Enums;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Log;
using MTCore.Interfaces.Modem;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Managers.Modem
{
    public interface INetworkModeStore
    {
        Task<bool> IsSwitchEnabled(string imei);
        Task<string?> GetRestoreMode(string imei);
        Task<bool> SetRestoreMode(string imei, string? mode);
        Task<List<string>> GetPendingRestores();
    }

    public enum NetworkRestoreResult { Restored, Stopped, Failed }

    public class NetworkModeSwitcher
    {
        public const string No2G = "NO_2G";
        public const string SwitchFailed = "NETWORK_SWITCH_FAILED";
        public const string Interrupted = "INTERRUPTED";

        private static readonly TimeSpan StopCheckInterval = TimeSpan.FromMilliseconds(250);

        private record ModeCommands(string Read, string ReadPattern, string Mode2G, Func<string, string> Set);

        private static readonly Dictionary<ModemTypeEnum, ModeCommands> Commands = new Dictionary<ModemTypeEnum, ModeCommands>
        {
            { ModemTypeEnum.Simcom7600, new ModeCommands("AT+CNMP?", @"\+CNMP:\s*(\d{1,3})", "13", mode => $"AT+CNMP={mode}") },
            { ModemTypeEnum.QuectelEG25, new ModeCommands("AT+QCFG=\"nwscanmode\"", @"\+QCFG:\s*""nwscanmode"",\s*(\d{1,3})", "1", mode => $"AT+QCFG=\"nwscanmode\",{mode},1") }
        };

        private readonly INetworkModeStore _store;
        private readonly ILogger<NetworkModeSwitcher> _logger;
        private readonly ConcurrentDictionary<string, (DateTime At, int Retries)> _restoreFailures = new ConcurrentDictionary<string, (DateTime At, int Retries)>();

        public NetworkModeSwitcher(INetworkModeStore store, ILogger<NetworkModeSwitcher> logger)
        {
            _store = store;
            _logger = logger;
        }

        public TimeSpan RegisterTimeout { get; init; } = TimeSpan.FromSeconds(60);
        public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(2);
        public TimeSpan RestoreInterval { get; init; } = TimeSpan.FromSeconds(2.5);
        public TimeSpan RestoreTimeout { get; init; } = TimeSpan.FromSeconds(40);
        public TimeSpan StartRestoreTimeout { get; init; } = TimeSpan.FromSeconds(5);
        public TimeSpan FirstRetry { get; init; } = TimeSpan.FromSeconds(15);
        public TimeSpan NextRetry { get; init; } = TimeSpan.FromMinutes(1);

        public static bool IsTested(ModemTypeEnum modemType, string? model)
        {
            return modemType == ModemTypeEnum.Simcom7600 && Regex.IsMatch(model?.Trim() ?? string.Empty, "^(SIMCOM_)?SIM7600G-H$", RegexOptions.IgnoreCase);
        }

        public async Task<bool> IsEnabled(IModemManager modem)
        {
            return Commands.ContainsKey(modem.ModemType) && await _store.IsSwitchEnabled(modem.IMEI);
        }

        public async Task<bool> IsRestorePending(string imei)
        {
            return await _store.GetRestoreMode(imei) != null;
        }

        public async Task<List<string>> GetPendingRestores()
        {
            var pending = await _store.GetPendingRestores();
            foreach (var imei in _restoreFailures.Keys.Where(k => !pending.Contains(k))) _restoreFailures.TryRemove(imei, out _);
            return pending;
        }

        public bool HasRestoreFailed(string imei)
        {
            return _restoreFailures.ContainsKey(imei);
        }

        public bool CanRestore(string imei, DateTime now)
        {
            return !_restoreFailures.TryGetValue(imei, out var failure) || now - failure.At >= (failure.Retries == 0 ? FirstRetry : NextRetry);
        }

        public bool RecordRestoreFailure(string imei, bool isRetry)
        {
            bool isNew = !_restoreFailures.TryGetValue(imei, out var failure);
            _restoreFailures[imei] = (DateTime.UtcNow, isRetry ? failure.Retries + 1 : 0);
            return isNew;
        }

        public async Task<string?> SwitchTo2G(IModemManager modem, Func<bool> trySwitch, CancellationToken cancellationToken)
        {
            var commands = Commands[modem.ModemType];
            string? current = await ReadMode(modem, commands);
            if (current == null) return SwitchFailed;

            if (current != commands.Mode2G)
            {
                try
                {
                    if (await _store.GetRestoreMode(modem.IMEI) == null && !await _store.SetRestoreMode(modem.IMEI, current)) return SwitchFailed;
                    if (await _store.GetRestoreMode(modem.IMEI) == null) return SwitchFailed;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "The network mode could not be saved, so the modem was not switched to 2G");
                    return SwitchFailed;
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (!trySwitch()) return Interrupted;

                await modem.LogEvent(ModemLogTypeEnum.Information, $"Switching to 2G for a balance check. The previous network mode {current} was saved.");
                if (!await Send(modem, commands.Set(commands.Mode2G))) return SwitchFailed;
            }
            else if (!trySwitch())
            {
                return Interrupted;
            }

            return await WaitUntilRegistered(modem, true, RegisterTimeout, cancellationToken) ? null : No2G;
        }

        public async Task<NetworkRestoreResult> Restore(IModemManager modem, TimeSpan timeout, Func<Task<bool>> shouldStop)
        {
            string? mode = await _store.GetRestoreMode(modem.IMEI);
            if (mode == null)
            {
                _restoreFailures.TryRemove(modem.IMEI, out _);
                return NetworkRestoreResult.Restored;
            }
            if (!Commands.TryGetValue(modem.ModemType, out var commands) || !Regex.IsMatch(mode, @"^\d{1,3}$")) return NetworkRestoreResult.Failed;

            if (await shouldStop()) return NetworkRestoreResult.Stopped;
            bool isRestored = await ReadMode(modem, commands) == mode;

            var clock = Stopwatch.StartNew();
            while (!isRestored)
            {
                if (await shouldStop()) return NetworkRestoreResult.Stopped;
                await Send(modem, commands.Set(mode));
                isRestored = await ReadMode(modem, commands) == mode;
                if (isRestored) break;

                if (clock.Elapsed + RestoreInterval > timeout)
                {
                    await modem.LogEvent(ModemLogTypeEnum.Warning, $"The modem did not accept the network mode {mode} yet. ModemTel will try again.");
                    return NetworkRestoreResult.Failed;
                }

                var wait = Stopwatch.StartNew();
                while (wait.Elapsed < RestoreInterval)
                {
                    if (await shouldStop()) return NetworkRestoreResult.Stopped;
                    var left = RestoreInterval - wait.Elapsed;
                    if (left > TimeSpan.Zero) await Task.Delay(left < StopCheckInterval ? left : StopCheckInterval);
                }
            }

            if (!await _store.SetRestoreMode(modem.IMEI, null)) return NetworkRestoreResult.Failed;
            _restoreFailures.TryRemove(modem.IMEI, out _);
            await modem.LogEvent(ModemLogTypeEnum.Information, $"The network mode {mode} was restored.");
            return NetworkRestoreResult.Restored;
        }

        public async Task RestoreBeforeReady(IModemManager modem)
        {
            try
            {
                if (!await IsRestorePending(modem.IMEI)) return;

                await Send(modem, "AT+CUSD=2");
                if (await Restore(modem, StartRestoreTimeout, () => Task.FromResult(false)) != NetworkRestoreResult.Restored)
                {
                    _logger.LogWarning("A modem started before its network mode could be restored. ModemTel will try again");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error restoring the network mode of a modem");
            }
        }

        public async Task<bool> WaitUntilRegistered(IModemManager modem, bool needs2G, TimeSpan timeout, CancellationToken cancellationToken)
        {
            DateTime end = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < end)
            {
                await Task.Delay(PollInterval, cancellationToken);
                var (success, response) = await modem.SendCommandAsync("AT+COPS?", 5000, true, true, "system");
                if (!success || modem.SimState != ModemSimStateEnum.Ready) continue;

                var match = Regex.Match(string.Join("\n", response), @"\+COPS:\s*\d,\d,""[^""]*""(?:,(\d+))?");
                if (match.Success && (!needs2G || match.Groups[1].Value is "0" or "1" or "3")) return true;
            }
            return false;
        }

        private static async Task<bool> Send(IModemManager modem, string command)
        {
            return (await modem.SendCommandAsync(command, 10000, true, false, "system")).success;
        }

        private static async Task<string?> ReadMode(IModemManager modem, ModeCommands commands)
        {
            var (success, response) = await modem.SendCommandAsync(commands.Read, 5000, true, false, "system");
            var match = Regex.Match(string.Join("\n", response), commands.ReadPattern);
            return success && match.Success ? match.Groups[1].Value : null;
        }
    }
}
