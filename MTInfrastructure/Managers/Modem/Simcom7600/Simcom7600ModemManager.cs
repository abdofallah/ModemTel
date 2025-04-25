using Microsoft.Extensions.Logging;
using MTCore.Entities.Enums;
using MTCore.Entities.Helpers;
using MTCore.Entities.Modem.Manager;
using MTCore.Interfaces.Modem;
using MTInfrastructure.Managers.Modem.Common;

namespace MTInfrastructure.Managers.Modem.Simcom7600
{
    public class Simcom7600ModemManager : GenericModemManager
    {
        private readonly Simcom7600AudioProcessor _simcomAudioProcessor;

        public override ModemTypeEnum ModemType => ModemTypeEnum.Simcom7600;

        // Properties forwarding to specific audio processor
        public override bool IsAudioEnabled => _simcomAudioProcessor.IsAudioEnabled;
        public override int AudioSampleRate => _simcomAudioProcessor.AudioSampleRate;
        public override int AudioBitsPerSample => _simcomAudioProcessor.AudioBitsPerSample;
        public override int AudioChannels => _simcomAudioProcessor.AudioChannels;


        public Simcom7600ModemManager(
            ICommandProcessor commandProcessor,
            ModemLogger? modemLogger,
            ModemSettings settings,
            ILogger systemLogger
        )
            : base(commandProcessor, modemLogger, settings, systemLogger) // Pass dependencies to base
        {
            // Create the specific audio processor for Simcom
            _simcomAudioProcessor = new Simcom7600AudioProcessor(modemLogger, commandProcessor, settings, systemLogger);

            // Forward the audio data event from the specific processor
            _simcomAudioProcessor.OnAudioDataReceived += (sender, args) =>
            {
                RaiseAudioDataReceived(args);
            };
        }

        // Implement Abstract Methods
        public override void SetModemLogger(IModemLogger modemLogger)
        {
            base.SetModemLogger(modemLogger);
            _simcomAudioProcessor.SetModemLogger(modemLogger);
        }

        protected override Task<bool> InitializeAudioHardwareAsync()
        {
            // For Simcom7600, initialization involves configuring parameters
            return _simcomAudioProcessor.InitializeAudioAsync();
        }

        protected override Task<bool> ConfigureAudioParametersAsync()
        {
            // Configuration is handled within InitializeAudioHardware for Simcom
            return Task.FromResult(true);
        }

        protected override Task<bool> StartModemAudioStreamAsync()
        {
            return _simcomAudioProcessor.StartAudioProcessingAsync();
        }

        protected override Task<bool> StopModemAudioStreamAsync()
        {
            return _simcomAudioProcessor.StopAudioProcessingAsync();
        }

        protected override Task<FunctionReturnResult> SendModemAudioDataAsync(byte[] data)
        {
            return _simcomAudioProcessor.SendAudioDataAsync(data);
        }

        // Dispose 
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _simcomAudioProcessor?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}