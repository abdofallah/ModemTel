using IqraCore.Entities.Modem.Log;
using IqraCore.Entities.Modem;

namespace IqraInfrastructure.Managers.Modem.Simcom7600
{
    public class Simcom7600CallManager
    {
        private readonly ModemLogger _logger;
        private readonly Simcom7600CommandProcessor _commandProcessor;
        private readonly Simcom7600StateManager _stateManager;
        private readonly Simcom7600AudioProcessor _audioProcessor;

        public Simcom7600CallManager(
            ModemLogger logger,
            Simcom7600CommandProcessor commandProcessor,
            Simcom7600StateManager stateManager,
            Simcom7600AudioProcessor audioProcessor)
        {
            _logger = logger;
            _commandProcessor = commandProcessor;
            _stateManager = stateManager;
            _audioProcessor = audioProcessor;

            // Subscribe to command processor events
            _commandProcessor.OnIncomingCall += (sender, args) =>
            {
                OnIncomingCall?.Invoke(this, args);
            };
        }

        // Events
        public event EventHandler<IqraCore.Entities.Modem.Events.CallEventArgs>? OnIncomingCall;

        // Properties
        public bool IsInCall => _stateManager.IsInCall;

        public async Task<bool> MakeCall(string phoneNumber)
        {
            if (_stateManager.IsInCall)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Warning, $"Cannot make call to {phoneNumber}: Already in call");
                return false;
            }

            if (_stateManager.State != ModemStateEnum.Ready)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Warning, $"Cannot make call to {phoneNumber}: Modem not ready");
                return false;
            }

            try
            {
                // ATD command for voice call (semicolon at end for voice call)
                var success = (await _commandProcessor.SendCommand($"ATD{phoneNumber};")).success;
                if (success)
                {
                    // Enable audio for the call
                    await _audioProcessor.EnableAudio();

                    _stateManager.SetCallState(true);
                    await _logger.LogEvent(ModemLogTypeEnum.Information, $"Call initiated to {phoneNumber}");
                }
                return success;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error making call to {phoneNumber}: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> AnswerCall()
        {
            if (_stateManager.IsInCall)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Warning, "Cannot answer call: Already in call");
                return false;
            }

            try
            {
                var success = (await _commandProcessor.SendCommand("ATA")).success;
                if (success)
                {
                    // Enable audio for the call
                    await _audioProcessor.EnableAudio();

                    _stateManager.SetCallState(true);
                    await _logger.LogEvent(ModemLogTypeEnum.Information, "Call answered");
                }
                return success;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error answering call: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> EndCall()
        {
            try
            {
                var success = (await _commandProcessor.SendCommand("ATH")).success;
                if (success)
                {
                    // Disable audio after call ends
                    await _audioProcessor.DisableAudio();

                    _stateManager.SetCallState(false);
                    await _logger.LogEvent(ModemLogTypeEnum.Information, "Call ended");
                }
                return success;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error ending call: {ex.Message}");
                return false;
            }
        }
    }
}
