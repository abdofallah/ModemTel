using MTCore.Entities.ModemPorts;
using Microsoft.Extensions.Logging;
using MTInfrastructure.Managers.Modem.Simcom7600;
using MTCore.Interfaces.Modem;

namespace MTInfrastructure.Managers.ModemPorts
{
    public class ModemPortsManager
    {
        private readonly ILogger<ModemPortsManager> _logger;
        private readonly ModemPortsService _modemPortsService;
        private Task? _taskRunner;
        private bool _isScanningModems;
        private CancellationTokenSource? _cancellationTokenSource;

        public ModemPortsManager(
            ILogger<ModemPortsManager> logger,
            ModemPortsService modemPortsService)
        {
            _logger = logger;
            _modemPortsService = modemPortsService;
        }

        public void StartAsync(CancellationTokenSource cancellationTokenSource)
        {
            if (_taskRunner != null && !_taskRunner.IsCompleted)
            {
                _logger.LogWarning("Modem scanning task is already running.");
                return;
            }

            _cancellationTokenSource = cancellationTokenSource;
            var token = _cancellationTokenSource.Token;

            _taskRunner = Task.Run(async () =>
            {
                _logger.LogInformation("Starting the scanning modems task.");
                while (!token.IsCancellationRequested)
                {
                    await ScanModemsCycle(token);

                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(1), token);
                    }
                    catch (TaskCanceledException)
                    {
                        break;
                    }
                }
                _logger.LogInformation("Modem scanning task stopped.");
            }, token);
        }

        private async Task ScanModemsCycle(CancellationToken cancellationToken) 
        {
            if (_isScanningModems)
            {
                return;
            }

            _isScanningModems = true;

            try
            {
                await _modemPortsService.ScanForModemsAsync(cancellationToken);
            }
            catch (OperationCanceledException) { /* Ignore */ }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during modem scan cycle");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                }
                catch (TaskCanceledException) { /* Ignore */ }
            }
            finally
            {
                _isScanningModems = false;
            }
        }

        public MTCore.Models.Modem.SmsStorageModel? GetSmsStorage(string imei) => _modemPortsService.GetSmsStorage(imei);

        public (ModemPortInfo? modemInfo, IModemManager? modemManager) GetModemByIMEI(string imei)
        {
            if (string.IsNullOrEmpty(imei)) return (null, null);

            if (_modemPortsService.DetectedModems.TryGetValue(imei, out var modemInfo) &&
                _modemPortsService.DetectedModemManagers.TryGetValue(imei, out var modemManager))
            {
                return (modemInfo, modemManager);
            }
            return (null, null);
        }

        public Dictionary<string, (ModemPortInfo? modemInfo, IModemManager? modemManager)> GetAllModems()
        {
            var result = new Dictionary<string, (ModemPortInfo? modemInfo, IModemManager? modemManager)>();

            var modemKeys = _modemPortsService.DetectedModems.Keys.ToList();

            foreach (var imei in modemKeys)
            {
                if (_modemPortsService.DetectedModems.TryGetValue(imei, out var modemInfo) &&
                    _modemPortsService.DetectedModemManagers.TryGetValue(imei, out var modemManager))
                {
                    result.Add(imei, (modemInfo, modemManager));
                }
            }
            return result;
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            if (_cancellationTokenSource == null || _taskRunner == null)
            {
                return; 
            }

            try
            {
                if (!_cancellationTokenSource.IsCancellationRequested)
                {
                    _cancellationTokenSource.Cancel();
                }

                await _taskRunner.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
            catch (OperationCanceledException) { /* Ignore */ }
            catch (TimeoutException) { /* Ignore */ }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while stopping the scanning task.");
            }
            finally
            {
                _taskRunner = null;
                _cancellationTokenSource?.Dispose();
                _cancellationTokenSource = null;
                _isScanningModems = false;
            }
        }
    }
}
