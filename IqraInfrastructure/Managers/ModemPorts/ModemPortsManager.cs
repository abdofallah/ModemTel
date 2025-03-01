using IqraCore.Entities.ModemPorts;
using IqraInfrastructure.Managers.Modem;
using Microsoft.Extensions.Logging;

namespace IqraInfrastructure.Managers.ModemPorts
{
    public class ModemPortsManager
    {
        private readonly ILogger<ModemPortsManager> _logger;
        private readonly ModemPortsService _modemPortsService;
        private Task? _taskRunner;
        private bool _isScanningModems;
        private CancellationTokenSource _cancellationTokenSource;

        public ModemPortsManager(
            ILogger<ModemPortsManager> logger,
            ModemPortsService modemPortsService)
        {
            _logger = logger;
            _modemPortsService = modemPortsService;

            // TODO move cancellation token out of here
            StartAsync(new CancellationTokenSource());
        }

        public void StartAsync(CancellationTokenSource cancellationTokenSource)
        {
            if (_taskRunner != null)
            {
                _logger.LogDebug("Task already exists, skipping");
                return;
            }

            _cancellationTokenSource = cancellationTokenSource;
            _taskRunner = Task.Run(() =>
            {
                ScanModems();
            }, _cancellationTokenSource.Token);
        }

        private async void ScanModems()
        {
            if (_cancellationTokenSource.IsCancellationRequested)
            {
                _isScanningModems = false;
                return;
            }

            if (_isScanningModems)
            {
                _logger.LogDebug("Modem scan already in progress, skipping this iteration");
                return;
            }

            try
            {
                await _modemPortsService.ScanForModems();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during modem scan");
            }
            finally
            {
                _isScanningModems = false;
                ScanModems();
            }
        }

        public ModemPortInfo<Simcom7600Manager>? GetModemByIMEI(string imei)
        {
            if (_modemPortsService.DetectedModems.TryGetValue(imei, out var modemInfo))
                return modemInfo;
            return null;
        }

        public IReadOnlyList<ModemPortInfo<Simcom7600Manager>> GetAllModems()
        {
            return _modemPortsService.DetectedModems.Values.ToList();
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            _cancellationTokenSource.Cancel();

            while (_isScanningModems)
            {
                await Task.Delay(100, cancellationToken);
            }  

            _taskRunner = null;
        }

        public void Dispose()
        {
            _taskRunner?.Dispose();
        }
    }
}
