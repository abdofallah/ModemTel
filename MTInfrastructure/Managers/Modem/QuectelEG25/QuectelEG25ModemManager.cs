using Microsoft.Extensions.Logging;
using MTCore.Entities.Enums;
using MTCore.Entities.Helpers;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem.Manager;
using MTCore.Entities.Modem.Quectel;
using MTCore.Interfaces.Modem;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Modem.Common;

// Conditional using for Windows Audio
#if OS_WINDOWS
using NAudio.Wave;
using NAudio.CoreAudioApi;
#endif

namespace MTInfrastructure.Managers.Modem.Quectel
{
    public class QuectelEG25ModemManager : GenericModemManager
    {
        private readonly QuectelUacInfo _uacInfo;
        private CancellationTokenSource? _callAudioCts;
        private bool _isAudioPathActive = false; // UAC path active status

        // Windows Specific Audio Resources
#if OS_WINDOWS
        private WasapiLoopbackCapture? _waveInDevice; // Capture from "Speaker" (Modem -> PC)
        private WasapiOut? _waveOutDevice;           // Playback to "Microphone" (PC -> Modem)
        private BufferedWaveProvider? _waveOutProvider; // Buffer for playback
        private MMDevice? _captureDevice; // The "Speaker" device representing modem output
        private MMDevice? _renderDevice; // The "Microphone" device representing modem input
#endif

        // Linux Specific Audio Resources (Placeholder)
#if OS_LINUX
        // private AlsaAudioHandler? _alsaHandler; // Placeholder for future Linux implementation
#endif

        public override ModemTypeEnum ModemType => ModemTypeEnum.QuectelEG25;

        // Audio Properties - UAC standard is typically 8kHz/16-bit Mono
        public override bool IsAudioEnabled => _isAudioPathActive; // Is the UAC path active?
        public override int AudioSampleRate => 8000;
        public override int AudioBitsPerSample => 16;
        public override int AudioChannels => 1;


        public QuectelEG25ModemManager(
            ICommandProcessor commandProcessor,
            ModemLogger modemLogger,
            ModemSettings settings,
            ILogger systemLogger,
            QuectelUacInfo uacInfo // Specific info needed for Quectel UAC
        )
            : base(commandProcessor, modemLogger, settings, systemLogger)
        {
            _uacInfo = uacInfo ?? throw new ArgumentNullException(nameof(uacInfo));
        }

        // --- Overridden Initialization ---

        public override async Task<bool> InitializeAsync()
        {
            // 1. Base Initialization (Connect AT port, basic checks, get IMEI)
            bool baseInitOk = await base.InitializeAsync();
            if (!baseInitOk)
            {
                return false;
            }

            // 2. Quectel Specific: Check and Enable UAC via AT Commands
            bool uacConfigOk = await ConfigureUacAsync();
            if (!uacConfigOk)
            {
                // If ConfigureUacAsync returned false because a reboot is needed,
                // the caller (ModemPortsService) should handle detection after reboot.
                // If it failed for other reasons, mark as Error.
                UpdateStateInternal(ModemStateEnum.Error);
                await LogEvent(ModemLogTypeEnum.Error, "Failed to configure Quectel UAC settings.");
                return false;
            }

            // 3. Initialize Audio Hardware (Finding UAC devices)
            // Note: ConfigureAudioParametersAsync (AT+QPCMV) is called later, just before starting audio stream.
            if (!await InitializeAudioHardwareAsync())
            {
                UpdateStateInternal(ModemStateEnum.Error);
                await LogEvent(ModemLogTypeEnum.Error, "Failed to initialize Quectel UAC audio devices.");
                return false;
            }

            // If all steps passed
            await LogEvent(ModemLogTypeEnum.Information, "Quectel EG25 Initialized Successfully.");
            return true;
        }


        /// <summary>
        /// Checks AT+QCFG="usbcfg" and enables UAC if necessary, potentially requiring a reboot.
        /// </summary>
        /// <returns>True if UAC is configured or command sent successfully (even if reboot needed), False on error.</returns>
        private async Task<bool> ConfigureUacAsync()
        {
            await LogEvent(ModemLogTypeEnum.Information, "Checking Quectel USB configuration for UAC...");
            var (cfgSuccess, cfgResponse) = await _commandProcessor.SendCommandAsync("AT+QCFG=\"usbcfg\"", isMultiLine: true);

            if (!cfgSuccess || !cfgResponse.Any(r => r.Contains("+QCFG: \"usbcfg\"")))
            {
                await LogEvent(ModemLogTypeEnum.Error, "Failed to query USB configuration (AT+QCFG=\"usbcfg\").");
                return false;
            }

            // Example Response: +QCFG: "usbcfg",0x2C7C,0x0125,1,1,1,1,1,0,0 <-- UAC Disabled
            // Example Response: +QCFG: "usbcfg",0x2C7C,0x0125,1,1,1,1,1,1,1 <-- UAC Enabled (check relevant index)
            // Need to find the correct index for UAC enable/disable based on Quectel docs for EG25 specific firmware.
            // Assuming the 9th parameter (index 8 after splitting by comma, after the string part) is the UAC switch based on documentation snippet.
            // WARNING: This index might vary! Verify with module documentation.

            string responseLine = cfgResponse.First(r => r.Contains("+QCFG: \"usbcfg\""));
            var parts = responseLine.Split(',');
            const int uacEnableIndex = 9; // Index of the UAC enable flag (0 or 1) after splitting

            if (parts.Length > uacEnableIndex)
            {
                string uacValue = parts[uacEnableIndex].Trim();
                if (uacValue == "0") // UAC is currently disabled
                {
                    await LogEvent(ModemLogTypeEnum.Information, "UAC is disabled in USB configuration. Attempting to enable...");

                    // Reconstruct the command with UAC enabled (1)
                    parts[uacEnableIndex] = "1"; // Change the 9th parameter to '1'
                    // The first part contains the command name, skip it when joining
                    string newConfigPayload = string.Join(",", parts.Skip(1)).Trim();
                    string enableCommand = $"AT+QCFG=\"usbcfg\",{newConfigPayload}";

                    await LogEvent(ModemLogTypeEnum.Information, $"Sending UAC enable command: {enableCommand}");
                    var (enableSuccess, _) = await _commandProcessor.SendCommandAsync(enableCommand);

                    if (enableSuccess)
                    {
                        await LogEvent(ModemLogTypeEnum.Warning, "UAC enabled. Module requires REBOOT to apply changes. Please wait for reconnection.");
                        // Send reboot command (AT+CFUN=1,1 is usually preferred over QPOWD)
                        await _commandProcessor.SendCommandAsync("AT+CFUN=1,1", timeout: 1000); // Send command, don't wait for full reboot
                        // The manager will likely be disposed by ModemPortsService upon disconnect.
                        // Return true here to indicate command sent, but the real success is reconnection later.
                        return true; // Signal that reboot was initiated
                    }
                    else
                    {
                        await LogEvent(ModemLogTypeEnum.Error, "Failed to send UAC enable command.");
                        return false;
                    }
                }
                else if (uacValue == "1")
                {
                    await LogEvent(ModemLogTypeEnum.Information, "UAC is already enabled in USB configuration.");
                    return true; // Already enabled
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"Unexpected value '{uacValue}' found for UAC enable flag in USB config: {responseLine}");
                    return false;
                }
            }
            else
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Could not parse UAC enable flag from USB config response: {responseLine}");
                return false;
            }
        }

        // --- Abstract Method Implementations ---

        protected override Task<bool> InitializeAudioHardwareAsync()
        {
            // Find the correct UAC devices based on _uacInfo
            bool success = false;
#if OS_WINDOWS
            success = FindWindowsUacDevices();
#elif OS_LINUX
            // success = InitializeLinuxUacDevices(); // Placeholder
             _systemLogger.LogWarning("Linux UAC audio is not yet implemented.");
             success = false; // Mark as failed on Linux for now
#else
            _systemLogger.LogError("Audio initialization not supported on this OS.");
            success = false;
#endif
            return Task.FromResult(success);
        }

        protected override async Task<bool> ConfigureAudioParametersAsync()
        {
            // Enable UAC data flow mode on the modem side using AT+QPCMV=1,2
            await LogEvent(ModemLogTypeEnum.Information, "Enabling Quectel UAC mode (AT+QPCMV=1,2).");
            var (success, _) = await _commandProcessor.SendCommandAsync("AT+QPCMV=1,2");
            if (!success)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Failed to enable UAC mode (AT+QPCMV=1,2).");
            }
            return success;
        }

        protected override Task<bool> StartModemAudioStreamAsync()
        {
            bool success = false;
            try
            {
                _callAudioCts = CancellationTokenSource.CreateLinkedTokenSource(_instanceCts.Token); // Use base class CTS

                // ConfigureAudioParametersAsync should be called *before* this
                // Consider calling it here again just in case? Or rely on Initialize? Let's assume initialized.

#if OS_WINDOWS
                success = StartWindowsUacAudio(_callAudioCts.Token);
#elif OS_LINUX
                // success = StartLinuxUacAudio(_callAudioCts.Token); // Placeholder
                 _systemLogger.LogWarning("Linux UAC audio start is not yet implemented.");
                 success = false;
#else
                _systemLogger.LogError("Audio start not supported on this OS.");
                success = false;
#endif
                _isAudioPathActive = success;
                if (success)
                {
                    LogEvent(ModemLogTypeEnum.Information, "UAC audio stream started.").FireAndForget(_systemLogger);
                }
                else
                {
                    LogEvent(ModemLogTypeEnum.Error, "Failed to start UAC audio stream.").FireAndForget(_systemLogger);
                }
            }
            catch (Exception ex)
            {
                LogEvent(ModemLogTypeEnum.Error, $"Exception starting UAC audio stream: {ex.Message}").FireAndForget(_systemLogger);
                _isAudioPathActive = false;
                success = false;
            }
            return Task.FromResult(success);
        }

        protected override Task<bool> StopModemAudioStreamAsync()
        {
            bool success = true;
            try
            {
                _callAudioCts?.Cancel();
                _isAudioPathActive = false; // Mark inactive immediately

#if OS_WINDOWS
                StopWindowsUacAudio();
#elif OS_LINUX
                // StopLinuxUacAudio(); // Placeholder
#endif
                LogEvent(ModemLogTypeEnum.Information, "UAC audio stream stopped.").FireAndForget(_systemLogger);

                // Optionally disable UAC mode on modem? AT+QPCMV=0
                // Might not be necessary if OS streams are stopped. Test this.
                // _commandProcessor.SendCommandAsync("AT+QPCMV=0").FireAndForget(_systemLogger);
            }
            catch (Exception ex)
            {
                LogEvent(ModemLogTypeEnum.Error, $"Exception stopping UAC audio stream: {ex.Message}").FireAndForget(_systemLogger);
                success = false;
            }
            finally
            {
                _callAudioCts?.Dispose();
                _callAudioCts = null;
            }
            return Task.FromResult(success);
        }


        protected override Task<FunctionReturnResult> SendModemAudioDataAsync(byte[] data)
        {
            var result = new FunctionReturnResult();
            if (!_isAudioPathActive)
            {
                result.Code = "AudioNotActive";
                result.Message = "UAC audio path is not active.";
                return Task.FromResult(result);
            }

#if OS_WINDOWS
            if (_waveOutProvider != null && _waveOutDevice != null && _waveOutDevice.PlaybackState != PlaybackState.Stopped)
            {
                try
                {
                    // Ensure buffer doesn't grow excessively large
                    if (_waveOutProvider.BufferedDuration.TotalSeconds < 2)
                    {
                         _waveOutProvider.AddSamples(data, 0, data.Length);
                         result.Success = true;
                    }
                    else
                    {
                         result.Code = "BufferFull";
                         result.Message = "Playback buffer duration exceeded limit.";
                         // Optionally log this as a warning
                    }
                }
                catch (Exception ex)
                {
                    result.Code = "NAudioWriteError";
                    result.Message = $"NAudio write error: {ex.Message}";
                    LogEvent(ModemLogTypeEnum.Error, $"Error sending audio data via NAudio: {ex.Message}").FireAndForget(_systemLogger);
                }
            }
            else
            {
                 result.Code = "DeviceNotReady";
                 result.Message = "NAudio playback device not ready or stopped.";
            }
#elif OS_LINUX
            // Send data via ALSA (Placeholder)
            // result = _alsaHandler?.WriteAudio(data) ?? new FunctionReturnResult { Success = false, Code="LinuxNotImpl", Message="ALSA write not implemented." };
            result.Success = false;
            result.Code="LinuxNotImpl";
            result.Message="Linux UAC audio send not implemented.";
            LogEvent(ModemLogTypeEnum.Warning, "Attempted to send audio data on Linux (not implemented).").FireAndForget(_systemLogger);
#else
            result.Success = false;
            result.Code = "UnsupportedOS";
            result.Message = "Sending audio data not supported on this OS.";
#endif

            return Task.FromResult(result);
        }

        // --- Windows UAC Audio Handling ---
#if OS_WINDOWS
        private bool FindWindowsUacDevices()
        {
            try
            {
                _captureDevice = null;
                _renderDevice = null;
                var enumerator = new MMDeviceEnumerator();
                var allDevices = enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active);

                // We need to find the specific devices linked to our modem's USB ID (_uacInfo.UsbDeviceId)
                // This often requires matching based on device instance ID or parent ID.
                // MMDevice has an ID property which is the endpoint ID, not the device instance ID.
                // We might need to iterate and look at device properties.

                // Simplification: Assume the _uacInfo.SoundCardNameHint helps.
                // Find the "Speaker" (Capture) endpoint for the modem
                _captureDevice = allDevices.FirstOrDefault(d =>
                    d.DataFlow == DataFlow.Render && // We *render* TO the modem's "speaker" to capture from it via loopback
                    d.FriendlyName.Contains(_uacInfo?.SoundCardNameHint ?? "USB Audio", StringComparison.OrdinalIgnoreCase));

                // Find the "Microphone" (Render) endpoint for the modem
                _renderDevice = allDevices.FirstOrDefault(d =>
                    d.DataFlow == DataFlow.Capture && // We *capture* FROM the modem's "microphone" to render to it
                     d.FriendlyName.Contains(_uacInfo?.SoundCardNameHint ?? "USB Audio", StringComparison.OrdinalIgnoreCase));

                if (_captureDevice == null)
                {
                     LogEvent(ModemLogTypeEnum.Error, $"Could not find UAC capture device (Speaker) matching hint: '{_uacInfo?.SoundCardNameHint}'").FireAndForget(_systemLogger);
                     return false;
                }
                 if (_renderDevice == null)
                {
                     LogEvent(ModemLogTypeEnum.Error, $"Could not find UAC render device (Microphone) matching hint: '{_uacInfo?.SoundCardNameHint}'").FireAndForget(_systemLogger);
                     return false;
                }

                LogEvent(ModemLogTypeEnum.Information, $"Found UAC Capture Device: {_captureDevice.FriendlyName} ({_captureDevice.ID})").FireAndForget(_systemLogger);
                LogEvent(ModemLogTypeEnum.Information, $"Found UAC Render Device: {_renderDevice.FriendlyName} ({_renderDevice.ID})").FireAndForget(_systemLogger);

                return true;
            }
            catch (Exception ex)
            {
                 LogEvent(ModemLogTypeEnum.Error, $"Error finding Windows UAC devices: {ex.Message}").FireAndForget(_systemLogger);
                 return false;
            }
        }

        private bool StartWindowsUacAudio(CancellationToken cancellationToken)
        {
            if (_captureDevice == null || _renderDevice == null)
            {
                LogEvent(ModemLogTypeEnum.Error, "Cannot start Windows UAC audio: Devices not found.").FireAndForget(_systemLogger);
                return false;
            }

            try
            {
                // --- Setup Capture (Modem -> PC) ---
                // Use WasapiLoopbackCapture to capture what's being "played" by the modem's speaker endpoint
                _waveInDevice = new WasapiLoopbackCapture(_captureDevice); // Capture from the modem's output device
                _waveInDevice.WaveFormat = new WaveFormat(AudioSampleRate, AudioBitsPerSample, AudioChannels); // 8kHz, 16-bit, Mono

                _waveInDevice.DataAvailable += (s, e) =>
                {
                    if (e.BytesRecorded > 0 && !_callAudioCts.IsCancellationRequested)
                    {
                        byte[] buffer = new byte[e.BytesRecorded];
                        Buffer.BlockCopy(e.Buffer, 0, buffer, 0, e.BytesRecorded);
                        RaiseAudioDataReceived(new AudioDataEventArgs(buffer)); // Forward to base event
                    }
                };
                _waveInDevice.RecordingStopped += (s, e) =>
                {
                     LogEvent(ModemLogTypeEnum.Warning, "UAC audio capture stopped unexpectedly.").FireAndForget(_systemLogger);
                     _isAudioPathActive = false;
                    // Consider trying to restart? Or let StopModemAudioStream handle cleanup.
                };

                // --- Setup Playback (PC -> Modem) ---
                _waveOutDevice = new WasapiOut(_renderDevice, AudioClientShareMode.Shared, true, 200); // Use the modem's input device
                _waveOutProvider = new BufferedWaveProvider(new WaveFormat(AudioSampleRate, AudioBitsPerSample, AudioChannels));
                _waveOutProvider.BufferDuration = TimeSpan.FromSeconds(5); // Increase buffer size slightly

                _waveOutDevice.Init(_waveOutProvider);

                // Start capturing and playback
                _waveOutDevice.Play();
                _waveInDevice.StartRecording();

                _isAudioPathActive = true;
                 LogEvent(ModemLogTypeEnum.Information, "Windows UAC audio capture and playback started.").FireAndForget(_systemLogger);
                return true;
            }
            catch (Exception ex)
            {
                 LogEvent(ModemLogTypeEnum.Error, $"Error starting Windows UAC audio: {ex.Message}").FireAndForget(_systemLogger);
                StopWindowsUacAudio(); // Clean up partial start
                return false;
            }
        }

        private void StopWindowsUacAudio()
        {
            _waveInDevice?.StopRecording();
            _waveOutDevice?.Stop();

            // Dispose NAudio objects
            _waveInDevice?.Dispose();
            _waveOutDevice?.Dispose();
            _waveInDevice = null;
            _waveOutDevice = null;
            _waveOutProvider = null; // Provider is disposed by WasapiOut

             LogEvent(ModemLogTypeEnum.Information, "Windows UAC audio capture and playback stopped.").FireAndForget(_systemLogger);
        }
#endif

        // --- Linux UAC Audio Handling (Placeholders) ---
#if OS_LINUX
        // private bool InitializeLinuxUacDevices() { /* TODO */ return false; }
        // private bool StartLinuxUacAudio(CancellationToken cancellationToken) { /* TODO */ return false; }
        // private void StopLinuxUacAudio() { /* TODO */ }
#endif


        // --- Dispose Pattern ---
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                LogEvent(ModemLogTypeEnum.Information, "Disposing QuectelEG25ModemManager...").FireAndForget(_systemLogger);
                // Ensure audio resources are stopped and released
                StopModemAudioStreamAsync().GetAwaiter().GetResult(); // Stop streams if running
            }
            // Call base dispose AFTER stopping specific resources
            base.Dispose(disposing);
        }
    }
}