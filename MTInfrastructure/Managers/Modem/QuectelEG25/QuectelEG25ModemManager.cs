using Microsoft.Extensions.Logging;
using MTCore.Entities.Enums;
using MTCore.Entities.Helpers;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem.Manager;
using MTCore.Entities.Modem.Quectel;
using MTCore.Interfaces.Modem;
using MTCore.Models.Modem;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Modem.Common;

namespace MTInfrastructure.Managers.Modem.Quectel
{
    public class QuectelEG25ModemManager : GenericModemManager
    {
        private readonly QuectelEG25AudioProcessor? _quectelAudioProcessor;
        private readonly QuectelUacInfo? _uacInfo;
        private readonly QuectelVoiceBridge? _voiceBridge;
        private readonly QuectelKeyHelper? _keyHelper;
        private readonly QuectelKeySource? _keySource;
        private static readonly TimeSpan MaxKeyHelperWait = TimeSpan.FromSeconds(10);

        public override ModemTypeEnum ModemType => ModemTypeEnum.QuectelEG25;
        public override bool IsAudioEnabled => _quectelAudioProcessor.IsAudioEnabled;
        public override VoiceHelperStateEnum VoiceHelperState => _voiceBridge?.State ?? VoiceHelperStateEnum.NotUsed;
        public override KeyPressesModel KeyPresses => KeyPressStatus.Get(_keyHelper?.GetStatus(IMEI) ?? (KeyPressStateEnum.NotUsed, null, null), _voiceBridge?.IsLinkLost == true);
        protected override bool AreModemKeysUsed => _keySource?.IsUsed != true;

        public QuectelEG25ModemManager(
            ICommandProcessor commandProcessor,
            ModemLogger? modemLogger,
            ModemSettings settings,
            ILogger systemLogger,
            QuectelUacInfo? uacInfo,
            QuectelVoiceBridge? voiceBridge = null,
            QuectelKeyHelper? keyHelper = null
        )
            : base(commandProcessor, modemLogger, settings, systemLogger)
        {
            _uacInfo = uacInfo;
            _voiceBridge = voiceBridge;
            _keyHelper = keyHelper;
            if (keyHelper != null) _keySource = new QuectelKeySource(keyHelper, () => IMEI, RaiseDtmfReceived, RaiseCallWarning);

            // Uac info could be null as it may require initalization
            if (_uacInfo != null)
            {
                _quectelAudioProcessor = new QuectelEG25AudioProcessor(modemLogger, systemLogger, commandProcessor, _uacInfo, settings, voiceBridge);
                _quectelAudioProcessor.OnAudioDataReceived += (sender, args) =>
                {
                    RaiseAudioDataReceived(args);
                };

                _quectelAudioProcessor.OnVoiceHelperWarning += (sender, warning) => RaiseCallWarning(warning);

                OnCallAnswered += async (sender, args) => await _quectelAudioProcessor?.StartAudioProcessingAsync();
                OnCallEnded += async (sender, args) => await _quectelAudioProcessor?.StopAudioProcessingAsync();
            }
        }

        protected override void HandleInCallChanged(bool isInCall)
        {
            if (isInCall) _keySource?.StartCall();
            else _keySource?.EndCall();
        }

        public override async Task<bool> InitializeAsync(bool setInitalizeSuccessStatus)
        {
            bool baseInitOk = await base.InitializeAsync(false);
            if (!baseInitOk)
            {
                return false;
            }

            var uacConfigResult = await ConfigureUacAsync();
            if (!uacConfigResult.Success)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Quectel UAC configuration check/enable failed: {uacConfigResult.Message}");
                UpdateStateInternal(ModemStateEnum.Error);
                return false;
            }
            else if (uacConfigResult.Data == -1)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Quectel modem requires reboot for UAC changes. Initialization will complete after restart.");
                return false;
            }

            if (_voiceBridge != null) await _voiceBridge.EnsureRunningAsync(AudioSampleRate);
            if (_keyHelper != null) await Task.WhenAny(_keyHelper.EnsureRunningAsync(_stopToken), Task.Delay(MaxKeyHelperWait));

            await QuectelNoticePort.EnsureAllPorts(_commandProcessor, (type, message) => LogEvent(type, message));

            // Enable DTMF
            var dtmfEnableResult = await _commandProcessor.SendCommandAsync("AT+QTONEDET=1", disableLogging: true);
            if (!dtmfEnableResult.success)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Quectel DTMF enable failed: {dtmfEnableResult.response}");
                // we ignore it as its not a major issue tho this shouldnt happen
            }

            if (!await InitializeAudioHardwareAsync())
            {
                UpdateStateInternal(ModemStateEnum.Error);
                return false;
            }

            if (setInitalizeSuccessStatus)
            {
                _isInitialized = true;
                await LogEvent(ModemLogTypeEnum.Information, "Quectel EG25 Initialized Successfully.");
                UpdateStateInternal(ModemStateEnum.Ready);
            }
            
            return true;
        }
        public override void SetModemLogger(IModemLogger modemLogger)
        {
            base.SetModemLogger(modemLogger);
            _quectelAudioProcessor?.SetModemLogger(modemLogger);
        }

        protected override Task<bool> ConfigureAudioParametersAsync()
        {
            // do nothing
            return Task.FromResult(true);
        }
        protected override Task<bool> InitializeAudioHardwareAsync()
        {
            if (_quectelAudioProcessor == null)
            {
                return Task.FromResult(false);
            }
            return _quectelAudioProcessor?.InitializeAudioAsync();
        }

        protected override async Task<bool> StartModemAudioStreamAsync()
        {
            if (_quectelAudioProcessor == null)
            {
                return false;
            }
            return await _quectelAudioProcessor.StartAudioProcessingAsync();
        }

        protected override async Task<bool> StopModemAudioStreamAsync()
        {
            if (_quectelAudioProcessor == null)
            {
                return false;
            }
            return await _quectelAudioProcessor.StopAudioProcessingAsync();
        }

        protected override Task<FunctionReturnResult> SendModemAudioDataAsync(byte[] data)
        {
            if (_quectelAudioProcessor == null)
            {
                return Task.FromResult(new FunctionReturnResult()
                {
                    Code = "AudioNotActive",
                    Message = "UAC audio path is not active."
                });
            }
            return _quectelAudioProcessor.SendAudioDataAsync(data);
        }

        public override Task<bool> ClearBufferedAudioAsync()
        {
            return _quectelAudioProcessor.ClearBufferedAudioAsync();
        }

        // Quectel Specific Methods
        private async Task<FunctionReturnResult<int?>> ConfigureUacAsync()
        {
            var result = new FunctionReturnResult<int?>();

            var sampleRateCommand = AudioSampleRate == 8000 ? "AT+QDAI=3,0,0,4,0,0,1" : "AT+QDAI=3,0,0,5,0,1,1";
            var (sampleRateSuccess, _) = await _commandProcessor.SendCommandAsync(sampleRateCommand, disableLogging: true);
            if (!sampleRateSuccess)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Failed to set audio sampling rate");
                result.Code = "ConfigureUacAsync:SamplingRateError";
                result.Message = "Failed to set audio sampling rate";
                return result;
            }

            var (cfgSuccess, cfgResponse) = await _commandProcessor.SendCommandAsync("AT+QCFG=\"usbcfg\"", isMultiLine: true, disableLogging: true);
            if (cfgSuccess && _uacInfo != null && !cfgResponse.Any(r => r.Contains("+QCFG: \"usbcfg\"")))
            {
                await LogEvent(ModemLogTypeEnum.Information, "Modem reports no usbcfg value, but its USB audio device is present. Using it.");

                result.Success = true;
                result.Data = 1;
                return result;
            }
            if (!cfgSuccess || !cfgResponse.Any(r => r.Contains("+QCFG: \"usbcfg\"")))
            {
                await LogEvent(ModemLogTypeEnum.Error, "Failed to query USB configuration (AT+QCFG=\"usbcfg\").");

                result.Code = "ConfigureUacAsync:USBConfigError";
                result.Message = "Failed to query USB configuration (AT+QCFG=\"usbcfg\").";
                return result;
            }

            string responseLine = cfgResponse.First(r => r.Contains("+QCFG: \"usbcfg\""));
            var parts = responseLine.Split(',');
            const int uacEnableIndex = 9; // WARNING: Verify this index!

            if (parts.Length > uacEnableIndex)
            {
                string uacValue = parts[uacEnableIndex].Trim();
                if (uacValue == "0")
                {
                    parts[uacEnableIndex] = "1";
                    string newConfigPayload = string.Join(",", parts.Skip(1)).Trim();
                    string enableCommand = $"AT+QCFG=\"usbcfg\",{newConfigPayload}";
                    var (enableSuccess, _) = await _commandProcessor.SendCommandAsync(enableCommand, disableLogging: true);

                    if (enableSuccess)
                    {
                        await _commandProcessor.SendCommandAsync("AT+QPOWD=0", timeout: 1000, disableLogging: true); // Don't wait for OK

                        result.Success = true; // Command sent
                        result.Data = -1; // Indicate reboot needed
                        return result;
                    }
                    else
                    {
                        await LogEvent(ModemLogTypeEnum.Error, "Failed to send UAC enable command.");

                        result.Code = "ConfigureUacAsync:EnableUacError";
                        result.Message = "Failed to send UAC enable command.";
                        return result;
                    }
                }
                else if (uacValue == "1")
                {
                    await LogEvent(ModemLogTypeEnum.Information, "UAC is already enabled in USB configuration.");

                    result.Success = true;
                    result.Data = 1; // Indicate already enabled
                    return result;
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"Unexpected value '{uacValue}' found for UAC enable flag: {responseLine}");

                    result.Code = "ConfigureUacAsync:UnexpectedUacValue";
                    result.Message = $"Unexpected value '{uacValue}' found for UAC enable flag: {responseLine}";
                    return result;
                }
            }
            else
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Could not parse UAC enable flag from USB config: {responseLine}");

                result.Code = "ConfigureUacAsync:ParseError";
                result.Message = $"Could not parse UAC enable flag from USB config: {responseLine}";
                return result;
            }
        }

        // Dispose
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _quectelAudioProcessor?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}