using MTCore.Entities.Modem.Events;
using MTCore.Entities.Modem.Log;

namespace MTInfrastructure.Managers.Modem.Simcom7600
{
    public class Simcom7600DtmfManager : IDisposable
    {
        private readonly ModemLogger _logger;
        private readonly Simcom7600CommandProcessor _commandProcessor;
        private readonly Simcom7600StateManager _stateManager;
        private bool _isDtmfEnabled;
        private bool _disposed;

        public Simcom7600DtmfManager(
            ModemLogger logger,
            Simcom7600CommandProcessor commandProcessor,
            Simcom7600StateManager stateManager)
        {
            _logger = logger;
            _commandProcessor = commandProcessor;
            _stateManager = stateManager;

            // Subscribe to command processor events for DTMF events
            _commandProcessor.OnDtmfReceived += (sender, args) =>
            {
                OnDtmfReceived?.Invoke(this, args);
            };
        }

        // Events
        public event EventHandler<DtmfEventArgs>? OnDtmfReceived;

        // Properties
        public bool IsDtmfEnabled => _isDtmfEnabled;

        public async Task<bool> EnableDtmf()
        {
            // todo SIMCOM7600g doesnt have enabling disabling capability
            return true;
        }

        public async Task<bool> DisableDtmf()
        {
            // todo SIMCOM7600g doesnt have enabling disabling capability
            return true;
        }

        public async Task<bool> SendDtmf(string digits)
        {
            if (!_stateManager.IsInCall)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Warning, "Cannot send DTMF: Not in call");
                return false;
            }

            try
            {
                // Send DTMF tones
                var success = (await _commandProcessor.SendCommand($"AT+VTS=\"{digits}\"")).success;
                if (success)
                {
                    await _logger.LogEvent(ModemLogTypeEnum.Information, $"DTMF tones sent: {digits}");
                }
                return success;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error sending DTMF tones {digits}: {ex.Message}");
                return false;
            }
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                // Clean up any resources if needed
            }
        }
    }
}
