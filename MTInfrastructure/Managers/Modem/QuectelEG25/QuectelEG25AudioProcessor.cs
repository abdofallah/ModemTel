using Microsoft.Extensions.Logging;
using MTCore.Entities.Modem;
using MTCore.Entities.Helpers;
using MTCore.Entities.Modem.Events;
using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem.Quectel;
using MTCore.Interfaces.Modem;
using MTInfrastructure.Helpers;
using MTCore.Entities.Modem.Manager;
using System.Runtime.InteropServices;
using System.Collections.Concurrent;
using MTInfrastructure.PlatformInterop.Linux;
using NAudio.Wave;
using NAudio.CoreAudioApi;

namespace MTInfrastructure.Managers.Modem.Quectel
{
    public class QuectelEG25AudioProcessor : IAudioProcessor
    {
        private IModemLogger? _modemLogger;
        private readonly ILogger _systemLogger;
        private readonly ICommandProcessor _commandProcessor;
        private readonly QuectelUacInfo _uacInfo;
        private readonly QuectelVoiceBridge? _voiceBridge;
        private static readonly TimeSpan MaxHelperWait = TimeSpan.FromSeconds(3);
        private readonly CancellationTokenSource _instanceCts;
        private readonly ModemSettings _settings;
        private bool _disposed;
        private bool _isAudioPathActive;

        // Events
        public event EventHandler<AudioDataEventArgs>? OnAudioDataReceived;
        public event EventHandler<string>? OnVoiceHelperWarning;

        // Platform Specific Resources
        // WINDOWS
        private WasapiCapture? _waveInDevice;
        private WasapiOut? _waveOutDevice;
        private BufferedWaveProvider? _waveOutProvider;
        private MMDevice? _captureDeviceEndpoint;
        private MMDevice? _renderDeviceEndpoint;
        // LINUX
        private IntPtr _alsaCaptureHandle = IntPtr.Zero;
        private IntPtr _alsaPlaybackHandle = IntPtr.Zero;
        private string? _alsaDeviceName;
        private Task? _alsaCaptureTask;
        private ConcurrentQueue<byte[]>? _alsaPlaybackQueue;
        private SemaphoreSlim? _alsaPlaybackSemaphore;
        private Task? _alsaPlaybackTask;

        // Properties
        public bool IsAudioEnabled => _isAudioPathActive;
        public bool IsAudioPathActive => _isAudioPathActive;
        public int AudioSampleRate { get; private set; }
        public int AudioBitsPerSample { get; private set; }
        public int AudioChannels { get; private set; }

        public QuectelEG25AudioProcessor(
            IModemLogger? modemLogger,
            ILogger systemLogger,
            ICommandProcessor commandProcessor,
            QuectelUacInfo uacInfo,
            ModemSettings settings,
            QuectelVoiceBridge? voiceBridge = null
        )
        {
            _modemLogger = modemLogger;
            _systemLogger = systemLogger;
            _commandProcessor = commandProcessor;
            _uacInfo = uacInfo;
            _voiceBridge = voiceBridge;
            _instanceCts = new CancellationTokenSource();
            _settings = settings;

            AudioSampleRate = settings.AudioSampleRate;
            AudioBitsPerSample = settings.AudioBitsPerSample;
            AudioChannels = settings.AudioChannels;
        }

        public Task<bool> InitializeAudioAsync()
        {
            bool success = false;

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                success = FindWindowsUacDevices();
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                success = FindLinuxUacDevice();
            }
            else
            {
                _systemLogger.LogError("Audio initialization not supported on this OS.");
                success = false;
            }

            if (!success)
            {
                LogEvent(ModemLogTypeEnum.Error, "Failed to find UAC audio device(s) for Quectel modem.").FireAndForget(_systemLogger);
            }
            return Task.FromResult(success);
        }
        public void SetModemLogger(IModemLogger modemLogger)
        {
            _modemLogger = modemLogger;
        }
 
        public async Task<bool> StartAudioProcessingAsync()
        {
            if (_isAudioPathActive)
            {
                LogEvent(ModemLogTypeEnum.Warning, "Audio processing already active.").FireAndForget(_systemLogger);
                return true;
            }

            bool success = false;
            try
            {
                var helperState = _voiceBridge == null ? VoiceHelperStateEnum.NotUsed : await _voiceBridge.EnsureRunningAsync(AudioSampleRate, MaxHelperWait);
                if (QuectelVoiceBridge.GetWarning(helperState) is { } warning)
                {
                    LogEvent(ModemLogTypeEnum.Warning, warning).FireAndForget(_systemLogger);
                    OnVoiceHelperWarning?.Invoke(this, warning);
                }

                var (successEnableUAC, _) = await _commandProcessor.SendCommandAsync("AT+QPCMV=1,2", disableLogging: true);
                success = successEnableUAC;

                if (success)
                {
                    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    {
                        success = StartWindowsUacAudio(_instanceCts.Token);
                    }
                    else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                    {
                        success = StartLinuxUacAudio(_instanceCts.Token);
                    }
                    else
                    {
                        _systemLogger.LogError("Audio start not supported on this OS.");
                        success = false;
                    }
                }
    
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
                // Ensure cleanup on partial failure
                StopAudioProcessingInternal();
            }
            return success;
        }
        public async Task<bool> StopAudioProcessingAsync()
        {
            if (!_isAudioPathActive)
            {
                return true; // Nothing to stop
            }

            bool success = StopAudioProcessingInternal();
            var (successEnableUAC, _) = await _commandProcessor.SendCommandAsync("AT+QPCMV=0", disableLogging: true);
            if (!successEnableUAC)
            {
                success = false;
            }

            return success;
        }
        private bool StopAudioProcessingInternal()
        {
            bool success = true;
            try
            {
                _isAudioPathActive = false; // Mark inactive immediately

                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    StopWindowsUacAudio();
                }
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    StopLinuxUacAudio();
                }

                LogEvent(ModemLogTypeEnum.Information, "UAC audio stream stopped.").FireAndForget(_systemLogger);
            }
            catch (Exception ex)
            {
                LogEvent(ModemLogTypeEnum.Error, $"Exception stopping UAC audio stream: {ex.Message}").FireAndForget(_systemLogger);
                success = false;
            }
            return success;
        }

        public Task<FunctionReturnResult> SendAudioDataAsync(byte[] data)
        {
            var result = new FunctionReturnResult();
            if (!_isAudioPathActive)
            {
                result.Code = "AudioNotActive";
                result.Message = "UAC audio path is not active.";
                return Task.FromResult(result);
            }
            if (data == null || data.Length == 0)
            {
                result.Code = "NoData";
                result.Message = "No audio data provided.";
                return Task.FromResult(result);
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                if (_waveOutProvider != null && _waveOutDevice != null && _waveOutDevice.PlaybackState != PlaybackState.Stopped)
                {
                    try
                    {
                        _waveOutProvider.AddSamples(data, 0, data.Length);
                        result.Success = true;
                    }
                    catch (Exception ex)
                    {
                        result.Code = "NAudioWriteError";
                        result.Message = $"NAudio write error: {ex.Message}";
                        LogEvent(ModemLogTypeEnum.Error, result.Message).FireAndForget(_systemLogger);
                    }
                }
                else
                {
                    result.Code = "DeviceNotReady";
                    result.Message = "NAudio playback device not ready or stopped.";
                }
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                if (_alsaPlaybackQueue != null && _alsaPlaybackSemaphore != null)
                {
                    _alsaPlaybackQueue.Enqueue(data);
                    _alsaPlaybackSemaphore.Release();
                    result.Success = true;
                }
                else
                {
                    result.Code = "AlsaNotReady";
                    result.Message = "ALSA playback components not initialized.";
                }
            }
            else
            {
                result.Success = false;
                result.Code = "UnsupportedOS";
                result.Message = "Sending audio data not supported on this OS.";
            }

            return Task.FromResult(result);
        }

        public async Task<bool> SetAudioVolumeAsync(int volume)
        {
            if (volume < 0 || volume > 100)
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"Invalid volume level: {volume}");
                return false;
            }

            try
            {
                int modemVolume = (volume * 5) / 100;
                var (success, _) = await _commandProcessor.SendCommandAsync($"AT+CLVL={modemVolume}");
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error setting audio volume: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> ClearBufferedAudioAsync()
        {
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    if (_waveOutProvider == null)
                    {
                        return false;
                    }

                    _waveOutProvider.ClearBuffer();
                    return true;
                }
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    if (_alsaPlaybackQueue == null)
                    {
                        return false;
                    }

                    _alsaPlaybackQueue.TryDequeue(out _); // Clear queue
                    _alsaPlaybackQueue.Clear();

                    return true;
                }

                return false;
            }
            catch (Exception ex) {
                return false;
            }
        }

        // WINDOWS Implementation
        private bool FindWindowsUacDevices()
        {
            try
            {
                _captureDeviceEndpoint = null;
                _renderDeviceEndpoint = null;
                var enumerator = new MMDeviceEnumerator();
                var allDevices = enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active);

                foreach (var device in allDevices)
                {
                    var deviceID = device.ID.ToString();

                    if (device.DataFlow == DataFlow.Render)
                    {
                        if (deviceID == _uacInfo.SpeakerDeviceId)
                        {
                            _captureDeviceEndpoint = device;
                        }
                    }
                    else if (device.DataFlow == DataFlow.Capture)
                    {
                        if (deviceID == _uacInfo.MicrophoneDeviceId)
                        {
                            _renderDeviceEndpoint = device;
                        }
                    }
                }


                if (_captureDeviceEndpoint == null) { LogEvent(ModemLogTypeEnum.Error, $"Could not find UAC capture device (Speaker) matching: '{_uacInfo.SpeakerDeviceId}'").FireAndForget(_systemLogger); return false; }
                if (_renderDeviceEndpoint == null) { LogEvent(ModemLogTypeEnum.Error, $"Could not find UAC render device (Microphone) matching: '{_uacInfo.MicrophoneDeviceId}'").FireAndForget(_systemLogger); return false; }
                return true;
            }
            catch (Exception ex) { LogEvent(ModemLogTypeEnum.Error, $"Error finding Windows UAC devices: {ex.Message}").FireAndForget(_systemLogger); return false; }
        }
        private void WarnIfWindowsDefaultDevice()
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                foreach (var (flow, deviceId, description) in new[]
                {
                    (DataFlow.Render, _uacInfo.SpeakerDeviceId, "output, so PC sounds will play into calls"),
                    (DataFlow.Capture, _uacInfo.MicrophoneDeviceId, "input, so other apps can record callers")
                })
                {
                    bool isDefault = new[] { Role.Console, Role.Multimedia, Role.Communications }.Any(role =>
                        enumerator.HasDefaultAudioEndpoint(flow, role) && enumerator.GetDefaultAudioEndpoint(flow, role).ID == deviceId);
                    if (isDefault) _systemLogger.LogWarning($"The EG25 is a Windows default sound {description}. Choose another device in Settings > System > Sound.");
                }
            }
            catch (Exception ex)
            {
                _systemLogger.LogWarning($"Could not check the Windows default sound devices: {ex.Message}");
            }
        }
        private bool StartWindowsUacAudio(CancellationToken cancellationToken)
        {
            if (_captureDeviceEndpoint == null || _renderDeviceEndpoint == null) { LogEvent(ModemLogTypeEnum.Error, "NAudio start error: Devices not found.").FireAndForget(_systemLogger); return false; }

            WarnIfWindowsDefaultDevice();

            try
            {
                var waveFormat = new WaveFormat(AudioSampleRate, AudioBitsPerSample, AudioChannels);

                // Capture
                _waveInDevice = new WasapiCapture(_renderDeviceEndpoint, false, 100); // try read 1600 bytes of data every 100ms | 1600bytes = 100ms audio buffer
                _waveInDevice.WaveFormat = waveFormat;
                _waveInDevice.DataAvailable += WaveIn_DataAvailable;
                _waveInDevice.RecordingStopped += WaveIn_RecordingStopped;
                Task.Run(async () =>
                    {
                        await Task.Delay(500, cancellationToken); // get rid of any or all delayed buffer
                        _waveInDevice.StartRecording();
                    },
                cancellationToken);
                        
                // Playback
                _waveOutDevice = new WasapiOut(_captureDeviceEndpoint, AudioClientShareMode.Shared, true, 40); // send 640bytes of data every 40ms | 640bytes = 40ms audio buffer
                _waveOutProvider = new BufferedWaveProvider(waveFormat) { BufferDuration = TimeSpan.FromSeconds(60), DiscardOnBufferOverflow = true };
                _waveOutDevice.Init(_waveOutProvider);
                _waveOutDevice.Play();

                return true;
            }
            catch (Exception ex)
            {
                LogEvent(ModemLogTypeEnum.Error, $"Error starting Windows UAC audio: {ex.Message}").FireAndForget(_systemLogger);
                StopWindowsUacAudio(); // Clean up partial start
                return false;
            }
        }
        private void WaveIn_DataAvailable(object? sender, WaveInEventArgs e)
        {
            if (e.BytesRecorded > 0 && !_instanceCts.IsCancellationRequested)
            {
                byte[] buffer = new byte[e.BytesRecorded];
                Buffer.BlockCopy(e.Buffer, 0, buffer, 0, e.BytesRecorded);
                OnAudioDataReceived?.Invoke(this, new AudioDataEventArgs(buffer, AudioSampleRate, AudioBitsPerSample, AudioChannels));
            }
        }
        private void WaveIn_RecordingStopped(object? sender, StoppedEventArgs e)
        {
            LogEvent(ModemLogTypeEnum.Warning, $"NAudio recording stopped. Exception: {e.Exception?.Message ?? "None"}").FireAndForget(_systemLogger);
            if (e.Exception != null)
            {
                StopAudioProcessingAsync().FireAndForget(_systemLogger);
            }
        }
        private void StopWindowsUacAudio()
        {
            _waveInDevice?.StopRecording();
            _waveOutDevice?.Stop();

            if (_waveInDevice != null)
            {
                _waveInDevice.DataAvailable -= WaveIn_DataAvailable;
                _waveInDevice.RecordingStopped -= WaveIn_RecordingStopped;
                _waveInDevice.Dispose();
                _waveInDevice = null;
            }
            if (_waveOutDevice != null)
            {
                _waveOutDevice.Dispose();
                _waveOutDevice = null;
            }
            _waveOutProvider = null;
        }

        // LINUX Implementation
        private bool FindLinuxUacDevice()
        {
            try
            {
                // UsbDeviceId in UacInfo should be the sysfs path of the parent USB device
                int targetSoundCardIndex = _uacInfo.AlsaCardIndex;
                _alsaDeviceName = AlsaAudioInterop.FindAlsaCardDeviceByUsbPath(targetSoundCardIndex);

                if (_alsaDeviceName != null)
                {
                    LogEvent(ModemLogTypeEnum.Information, $"Found ALSA device '{_alsaDeviceName}' for USB path '{targetSoundCardIndex}'.").FireAndForget(_systemLogger);
                    return true;
                }
                else
                {
                    LogEvent(ModemLogTypeEnum.Error, $"Could not find ALSA sound card corresponding to USB path '{targetSoundCardIndex}'.").FireAndForget(_systemLogger);
                    return false;
                }
            }
            catch (Exception ex)
            {
                 LogEvent(ModemLogTypeEnum.Error, $"Error finding Linux ALSA device: {ex.Message}").FireAndForget(_systemLogger);
                 return false;
            }
        } 
        private bool StartLinuxUacAudio(CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(_alsaDeviceName))
            {
                 LogEvent(ModemLogTypeEnum.Error, "Cannot start ALSA audio: Device name not resolved.").FireAndForget(_systemLogger);
                return false;
            }

            // Ensure previous handles are closed (shouldn't happen if Stop worked)
            StopLinuxUacAudio();

             _alsaPlaybackQueue = new ConcurrentQueue<byte[]>();
             _alsaPlaybackSemaphore = new SemaphoreSlim(0);

            try
            {
                // Open Playback Device
                _alsaPlaybackHandle = AlsaAudioInterop.OpenDevice(_alsaDeviceName, SndPcmStream.Playback, SndPcmOpenMode.None);
                if (_alsaPlaybackHandle == IntPtr.Zero) return false; // Error logged in OpenDevice
                if (!AlsaAudioInterop.SetHardwareParams(_alsaPlaybackHandle, (uint)AudioSampleRate, (uint)AudioChannels, SndPcmFormat.S16_LE))
                { AlsaAudioInterop.CloseDevice(ref _alsaPlaybackHandle); return false; }

                // Open Capture Device
                _alsaCaptureHandle = AlsaAudioInterop.OpenDevice(_alsaDeviceName, SndPcmStream.Capture, SndPcmOpenMode.None);
                if (_alsaCaptureHandle == IntPtr.Zero)
                { AlsaAudioInterop.CloseDevice(ref _alsaPlaybackHandle); return false; } // Clean up playback handle
                if (!AlsaAudioInterop.SetHardwareParams(_alsaCaptureHandle, (uint)AudioSampleRate, (uint)AudioChannels, SndPcmFormat.S16_LE))
                { AlsaAudioInterop.CloseDevice(ref _alsaCaptureHandle); AlsaAudioInterop.CloseDevice(ref _alsaPlaybackHandle); return false; }


                 // Start Capture Task
                 _alsaCaptureTask = Task.Run(() => AlsaCaptureLoop(cancellationToken), cancellationToken);

                 // Start Playback Task
                 _alsaPlaybackTask = Task.Run(() => AlsaPlaybackLoop(cancellationToken), cancellationToken);

                return true;
            }
            catch (Exception ex)
            {
                 LogEvent(ModemLogTypeEnum.Error, $"Error starting ALSA audio: {ex.Message}").FireAndForget(_systemLogger);
                StopLinuxUacAudio(); // Clean up
                return false;
            }
        }
        private void AlsaCaptureLoop(CancellationToken cancellationToken)
        {
            IntPtr handle = _alsaCaptureHandle; // Capture handle for this thread
            if (handle == IntPtr.Zero) return;

            // Determine buffer size based on desired latency (e.g., 40ms)
            int bufferFrames = (AudioSampleRate * 40) / 1000;
            int frameSize = (AudioBitsPerSample / 8) * AudioChannels; // Bytes per frame
            byte[] buffer = new byte[bufferFrames * frameSize];
            var bufferHandle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            IntPtr bufferPtr = bufferHandle.AddrOfPinnedObject();

            try
            {
                while (!cancellationToken.IsCancellationRequested && handle != IntPtr.Zero)
                {
                    long framesRead = AlsaAudioInterop.ReadFromDevice(handle, bufferPtr, bufferFrames);

                    if (framesRead > 0)
                    {
                        int bytesRead = (int)(framesRead * frameSize);
                        byte[] capturedData = new byte[bytesRead];
                        Marshal.Copy(bufferPtr, capturedData, 0, bytesRead);
                        OnAudioDataReceived?.Invoke(this, new AudioDataEventArgs(capturedData, AudioSampleRate, AudioBitsPerSample, AudioChannels));
                    }
                    else if (framesRead < 0) // Error
                    {
                        LogEvent(ModemLogTypeEnum.Error, $"ALSA read error (code: {framesRead}). Stopping capture.").FireAndForget(_systemLogger);
                        break; // Exit loop on error
                    }
                    // If framesRead == 0, EAGAIN might have occurred (non-blocking), just loop again
                }
            }
            catch (Exception ex)
            {
                LogEvent(ModemLogTypeEnum.Error, $"Exception in ALSA capture loop: {ex.Message}").FireAndForget(_systemLogger);
            }
            finally
            {
                if (bufferHandle.IsAllocated) bufferHandle.Free();
                LogEvent(ModemLogTypeEnum.Information, "ALSA capture loop finished.").FireAndForget(_systemLogger);
                // Don't close handle here, StopLinuxUacAudio handles it
            }
        }
        private async Task AlsaPlaybackLoop(CancellationToken cancellationToken)
        {
            IntPtr handle = _alsaPlaybackHandle; // Capture handle for this thread
            if (handle == IntPtr.Zero || _alsaPlaybackQueue == null || _alsaPlaybackSemaphore == null) return;


            int bufferFrames = (AudioSampleRate * 40) / 1000;
            int frameSize = (AudioBitsPerSample / 8) * AudioChannels; // Bytes per frame
            int bufferSize = bufferFrames * frameSize;

            try
            {
                while (!cancellationToken.IsCancellationRequested && handle != IntPtr.Zero)
                {
                    await _alsaPlaybackSemaphore.WaitAsync(cancellationToken);
                    if (cancellationToken.IsCancellationRequested || handle == IntPtr.Zero) break;

                    if (_alsaPlaybackQueue.TryDequeue(out byte[]? data))
                    {
                        if (data != null && data.Length > 0)
                        {
                            int bytesWritten = 0;
                            while (bytesWritten < data.Length && !cancellationToken.IsCancellationRequested && handle != IntPtr.Zero)
                            {
                                int bytesToWrite = Math.Min(bufferSize, data.Length - bytesWritten);
                                var dataHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
                                IntPtr dataPtr = IntPtr.Add(dataHandle.AddrOfPinnedObject(), bytesWritten); // Pointer to current position

                                try
                                {
                                    long framesToWrite = bytesToWrite / frameSize;
                                    long framesWritten = AlsaAudioInterop.WriteToDevice(handle, dataPtr, framesToWrite);

                                    if (framesWritten > 0)
                                    {
                                        bytesWritten += (int)(framesWritten * frameSize);
                                    }
                                    else if (framesWritten < 0) // Error
                                    {
                                        LogEvent(ModemLogTypeEnum.Error, $"ALSA write error (code: {framesWritten}). Stopping playback loop.").FireAndForget(_systemLogger);
                                        // Possibly try snd_pcm_recover here?
                                        goto PlaybackLoopEnd; // Break outer loop
                                    }
                                    // If framesWritten == 0, try again? Or buffer full?
                                }
                                finally
                                {
                                    if (dataHandle.IsAllocated) dataHandle.Free();
                                }
                            }
                        }
                    }
                }
            PlaybackLoopEnd:;
            }
            catch (OperationCanceledException) { /* Expected */ }
            catch (Exception ex)
            {
                LogEvent(ModemLogTypeEnum.Error, $"Exception in ALSA playback loop: {ex.Message}").FireAndForget(_systemLogger);
            }
            finally
            {
                LogEvent(ModemLogTypeEnum.Information, "ALSA playback loop finished.").FireAndForget(_systemLogger);
                // Don't close handle here, StopLinuxUacAudio handles it
            }
        }
        private void StopLinuxUacAudio()
        {
            // Signal tasks to stop (implicitly via _instanceCts in Start method)
            // Wait briefly for tasks? Not strictly necessary if handles are closed.

            // Close ALSA handles
            AlsaAudioInterop.CloseDevice(ref _alsaCaptureHandle);
            AlsaAudioInterop.CloseDevice(ref _alsaPlaybackHandle);

            // Clean up queue/semaphore
            _alsaPlaybackSemaphore?.Release(); // Release any waiting threads
             _alsaPlaybackQueue = null;
             _alsaPlaybackSemaphore = null;
             _alsaCaptureTask = null;
             _alsaPlaybackTask = null;
        }


        private async Task LogEvent(ModemLogTypeEnum type, string message, ModemATCommandData? command = null, bool isUserGenerated = false)
        {
            // No logging if command requests it or no command
            if (command?.DisableLogging ?? false) return;

            if (_modemLogger != null)
            {
                await _modemLogger.LogEvent(type, message, command, isUserGenerated);
            }
            else
            {
                var logLevel = type switch
                {
                    ModemLogTypeEnum.Error => LogLevel.Error,
                    ModemLogTypeEnum.Warning => LogLevel.Warning,
                    _ => LogLevel.Information,
                };
                _systemLogger.Log(logLevel, $"[{_settings?.ParentPort ?? "N/A"}] {message}");
            }
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                {
                    _instanceCts.Cancel();
                    StopAudioProcessingInternal();
                    _instanceCts.Dispose();
                }
                _disposed = true;
            }
        }
    }
}