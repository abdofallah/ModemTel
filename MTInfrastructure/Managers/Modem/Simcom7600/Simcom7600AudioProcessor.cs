using Microsoft.Extensions.Logging;
using MTCore.Entities.Helpers;
using MTCore.Entities.Modem.Events;
using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem.Manager;
using MTCore.Interfaces.Modem;
using MTInfrastructure.Helpers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using SerialPortInternal = Serialib_Port.SerialPort;

namespace MTInfrastructure.Managers.Modem.Simcom7600
{
    public class Simcom7600AudioProcessor : IAudioProcessor
    {
        private const int SampleRateReads = 3;
        private static readonly ConcurrentDictionary<string, bool> RateResetAttempts = new ConcurrentDictionary<string, bool>();

        private readonly SerialPortInternal _audioSerialPort;
        private IModemLogger? _modemLogger;
        private readonly ICommandProcessor _commandProcessor;
        private readonly ModemSettings _settings;
        private readonly ILogger _systemLogger;
        private readonly CancellationTokenSource _instanceCts;
        private bool _isAudioConfigured;
        private bool _disposed;

        // Read Task related
        private Task? _audioReadTask;
        private bool _isReadingAudio;

        // Write Task related
        private readonly ConcurrentQueue<byte[]> _audioWriteBuffer = new ConcurrentQueue<byte[]>();
        private readonly SemaphoreSlim _writeBufferSemaphore = new SemaphoreSlim(0);
        private Task? _audioWriteTask;
        private bool _isWritingAudio;
        private int _clearVersion;

        private CancellationTokenSource? _callAudioCts;
        
        // Properties
        public bool IsAudioEnabled => _isAudioConfigured && IsAudioPathActive;
        public bool IsAudioPathActive => _audioSerialPort.IsOpen;
        public int AudioSampleRate  { get; private set; }
        public int AudioBitsPerSample { get; private set; }
        public int AudioChannels { get; private set; }

        // Events
        public event EventHandler<AudioDataEventArgs>? OnAudioDataReceived;

        public Simcom7600AudioProcessor(
            IModemLogger? modemLogger,
            ICommandProcessor commandProcessor,
            ModemSettings settings,
            ILogger systemLogger
        )
        {
            _modemLogger = modemLogger;
            _systemLogger = systemLogger;

            _commandProcessor = commandProcessor;
            _settings = settings;
            
            _audioSerialPort = new SerialPortInternal();
            _instanceCts = new CancellationTokenSource();

            AudioSampleRate = settings.AudioSampleRate;
            AudioBitsPerSample = settings.AudioBitsPerSample;
            AudioChannels = settings.AudioChannels;
        }

        public void SetModemLogger(IModemLogger modemLogger)
        {
            _modemLogger = modemLogger;
        }

        public async Task<bool> OpenAudioPortAsync()
        {
            if (IsAudioPathActive) return true;

            try
            {
                if (_audioSerialPort.Open(_settings.AudioPort, 115200))
                {
                    return true;
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"Failed to open audio port (native error).");
                    return false;
                }
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error opening audio port: {ex.Message}");
                return false;
            }            
        }

        public void CloseAudioPort()
        {
            if (IsAudioPathActive)
            {
                try
                {
                    _audioSerialPort.Close();
                }
                catch (Exception ex)
                {
                    _modemLogger.LogEvent(ModemLogTypeEnum.Error, $"Error closing audio port: {ex.Message}").FireAndForget(_systemLogger);
                }
            }
        }

        public async Task<bool> InitializeAudioAsync()
        {
            if (_isAudioConfigured) return true;

            if (!await ConfigureAudioParameters())
            {
                await LogEvent(ModemLogTypeEnum.Error, "Failed to configure audio parameters");
                return false;
            }

            _isAudioConfigured = true;
            return true;
        }

        private async Task<bool> ConfigureAudioParameters()
        {
            try
            {
                var transaction = _commandProcessor.CreateTransaction("ConfigureAudio");
                transaction.StopOnFailure = false;

                // Disable Audio by default (AT+CPCMREG=0)
                transaction.AddCommand(CreateSingleCommand("AT+CPCMREG=0"));

                // Set sample rate (AT+CPCMFRM)
                string sampleRateParam = AudioSampleRate == 16000 ? "1" : "0"; // 0=8k, 1=16k
                transaction.AddCommand(CreateSingleCommand($"AT+CPCMFRM={sampleRateParam}"));

                var (success, _) = await _commandProcessor.ExecuteTransactionAsync(transaction);
                if (!success)
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"The audio settings were not fully confirmed: {string.Join(", ", transaction.FailedCommands)}.");
                }

                string? currentRateParam = await ReadSampleRateAsync();
                if (currentRateParam == null)
                {
                    await LogEvent(ModemLogTypeEnum.Warning, $"The modem did not say which audio rate it uses, so {AudioSampleRate} Hz could not be confirmed. If calls sound too fast or too slow, unplug the modem and plug it back in.");
                    return true;
                }
                if (currentRateParam != sampleRateParam)
                {
                    await ResetForSampleRateAsync();
                    return false;
                }

                RateResetAttempts.TryRemove(_settings.ParentPort, out _);
                return true;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error configuring audio parameters: {ex.Message}");
                return false;
            }
        }
  
        private ModemATCommandData CreateSingleCommand(string text)
        {
            var command = _commandProcessor.CreateCommand(text, disableLogging: true);
            command.IsSentOnce = true;
            return command;
        }

        private async Task<string?> ReadSampleRateAsync()
        {
            for (int attempt = 0; attempt < SampleRateReads; attempt++)
            {
                if (attempt > 0) await Task.Delay(200);
                var (_, response) = await _commandProcessor.SendCommandAsync("AT+CPCMFRM?", isMultiLine: true);
                var rate = response.Select(line => Regex.Match(line, @"^\+CPCMFRM:\s*([01])$")).FirstOrDefault(match => match.Success);
                if (rate != null) return rate.Groups[1].Value;
            }
            return null;
        }

        private async Task ResetForSampleRateAsync()
        {
            var (callsRead, calls) = await _commandProcessor.SendCommandAsync("AT+CLCC", isMultiLine: true);
            if (!callsRead || calls.Any(line => line.Contains("+CLCC:")))
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"The modem must be reset to use {AudioSampleRate} Hz audio, but it may have an active call. Trying again shortly.");
                return;
            }

            if (!RateResetAttempts.TryAdd(_settings.ParentPort, true))
            {
                await LogEvent(ModemLogTypeEnum.Error, $"The modem was reset but still does not use {AudioSampleRate} Hz audio. Unplug it and plug it back in.");
                return;
            }

            var (reset, _) = await _commandProcessor.SendCommandAsync("AT+CRESET", timeout: 5000);
            if (reset)
            {
                await LogEvent(ModemLogTypeEnum.Information, $"Resetting the modem to switch its audio to {AudioSampleRate} Hz.");
            }
            else
            {
                RateResetAttempts.TryRemove(_settings.ParentPort, out bool _);
                await LogEvent(ModemLogTypeEnum.Error, "The modem did not accept the reset needed to change its audio rate.");
            }
        }

        private async Task<bool> EnablePcmStreamAsync()
        {
            try
            {
                const int MaxAttempts = 3;
                for (int attempt = 1; attempt <= MaxAttempts; attempt++)
                {
                    var (success, response) = await _commandProcessor.SendCommandAsync("AT+CPCMREG=1");
                    if (success) return true;

                    var (_, state) = await _commandProcessor.SendCommandAsync("AT+CPCMREG?", isMultiLine: true);
                    if (state.Any(line => line.Contains("+CPCMREG: 1"))) return true;

                    await LogEvent(ModemLogTypeEnum.Error, $"Failed to send AT+CPCMREG=1 (attempt {attempt}): response:{string.Join(", ", response)}");
                    await Task.Delay(200);
                }

                return false;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception enabling PCM stream: {ex.Message}");
                return false;
            }

        }

        private async Task<bool> DisablePcmStreamAsync()
        {
            try
            {
                if (_audioSerialPort.IsOpen)
                {
                    try { _audioSerialPort.FlushReceiver(); } catch { }
                }

                // AT+CPCMREG=0 disables PCM data transfer
                var (success, _) = await _commandProcessor.SendCommandAsync("AT+CPCMREG=0");
                if (!success)
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Failed to send AT+CPCMREG=0");
                }

                await LogEvent(ModemLogTypeEnum.Information, "Audio disabled");
                return true;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error disabling audio: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> StartAudioProcessingAsync()
        {
            if (_isReadingAudio || _isWritingAudio)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Audio processing already started. Stopping previous instance first.");
                await StopAudioProcessingAsync();
            }

            if (!_isAudioConfigured)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Cannot start audio processing: Audio not initialized/configured.");
                return false;
            }

            if (!await OpenAudioPortAsync())
            {
                await LogEvent(ModemLogTypeEnum.Error, "Cannot start audio processing: Failed to open audio port.");
                return false;
            }

            if (!await EnablePcmStreamAsync())
            {
                await LogEvent(ModemLogTypeEnum.Error, "Cannot start audio processing: Failed to enable PCM stream.");
                CloseAudioPort();
                return false;
            }

            _callAudioCts = CancellationTokenSource.CreateLinkedTokenSource(_instanceCts.Token);

            _isReadingAudio = true;
            _audioReadTask = Task.Run(() => ProcessAudioReadAsync(_callAudioCts.Token), _callAudioCts.Token);

            _isWritingAudio = true;
            _audioWriteTask = Task.Run(() => ProcessAudioWriteAsync(_callAudioCts.Token), _callAudioCts.Token);

            return true;
        }


        public async Task<bool> StopAudioProcessingAsync()
        {
            if (!_isReadingAudio && !_isWritingAudio)
            {
                return true;
            }

            _callAudioCts?.Cancel();
            _isReadingAudio = false;
            _isWritingAudio = false;
            _writeBufferSemaphore.Release();

            // Wait for Tasks to Finish (with timeout)
            var tasksToWait = new List<Task>();
            if (_audioReadTask != null) tasksToWait.Add(_audioReadTask);
            if (_audioWriteTask != null) tasksToWait.Add(_audioWriteTask);
            if (tasksToWait.Count > 0)
            {
                try
                {
                    // Wait for max 2 seconds for tasks to complete
                    await Task.WhenAll(tasksToWait).WaitAsync(TimeSpan.FromSeconds(2));
                }
                catch (TimeoutException)
                {
                    await LogEvent(ModemLogTypeEnum.Warning, "Timeout waiting for audio tasks to stop.");
                }
                catch (OperationCanceledException) { /* ignore */ }
                catch (Exception ex)
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"Exception waiting for audio tasks: {ex.Message}");
                }
            }

            // Clear any remaining data in the buffer
            while (_audioWriteBuffer.TryDequeue(out _)) { }

            // Disable PCM Stream on Modem
            await DisablePcmStreamAsync();

            // Close Audio Port
            CloseAudioPort();

            // Clean up resources
            _callAudioCts?.Dispose();
            _callAudioCts = null;
            _audioReadTask = null;
            _audioWriteTask = null;

            return true;
        }

        private async Task ProcessAudioReadAsync(CancellationToken cancellationToken)
        {
            var readBuffer = new byte[_settings.AudioReadBufferSize];

            while (_isReadingAudio && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (!IsAudioPathActive)
                    {
                        // todo maybe throw error? seems critical, should break out of loop
                        await Task.Delay(100, cancellationToken);
                        continue;
                    }

                    try
                    {
                        readBuffer = _audioSerialPort.ReadBytes(_settings.AudioReadBufferSize, 100);
                    }
                    catch (TimeoutException)
                    {
                        continue;
                    }
                    catch (Exception ex)
                    {
                        await LogEvent(ModemLogTypeEnum.Error, $"Audio Read: Exception: {ex.GetType().Name} - {ex.Message}");
                        await Task.Delay(500, cancellationToken);
                        continue;
                    }

                    if (readBuffer.Length > 0)
                    {
                        OnAudioDataReceived?.Invoke(this, new AudioDataEventArgs(readBuffer, AudioSampleRate, AudioBitsPerSample, AudioChannels));
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"Audio Read: Unhandled loop exception: {ex.Message}");
                    await Task.Delay(100, cancellationToken); // Delay before retry
                }
            }
        }

        public async Task<FunctionReturnResult> SendAudioDataAsync(byte[] data)
        {
            var result = new FunctionReturnResult();

            if (data == null || data.Length == 0)
            {
                result.Code = "SendAudioData:NoData";
                result.Message = "No audio data provided.";
                result.Success = true;
                return result;
            }

            if (!_isWritingAudio || !IsAudioPathActive || _callAudioCts == null || _callAudioCts.IsCancellationRequested)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Audio writing not active or port closed.");
                result.Code = "SendAudioData:NotActive";
                result.Message = "Audio writing not active or port closed.";
                result.Success = true;
                return result;
            }

            try
            {
                _audioWriteBuffer.Enqueue(data);
                _writeBufferSemaphore.Release();

                result.Success = true;
                return result;
            }
            catch (ObjectDisposedException)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Semaphore was disposed.");
                result.Code = "SendAudioData:Disposed";
                result.Message = "Semaphore was disposed.";
                return result;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error queueing audio data: {ex.Message}");
                result.Code = "SendAudioData:QueueError";
                result.Message = "Failed to queue audio data: " + ex.Message;
                return result;
            }
        }

        private async Task ProcessAudioWriteAsync(CancellationToken cancellationToken)
        {
            const int FrameMs = 40;
            const int MaxBufferedMs = 200;
            const int MaxWriteAttempts = 6;

            int bytesPerMs = (AudioBitsPerSample / 8) * AudioChannels * AudioSampleRate / 1000;
            int frameBytes = bytesPerMs * FrameMs;
            var pending = new List<byte>();
            var clock = Stopwatch.StartNew();
            double bufferedUntilMs = 0;
            int clearVersion = Volatile.Read(ref _clearVersion);

            try
            {
                while (_isWritingAudio && !cancellationToken.IsCancellationRequested)
                {
                    await _writeBufferSemaphore.WaitAsync(cancellationToken);

                    while (_isWritingAudio && !cancellationToken.IsCancellationRequested)
                    {
                        int currentClearVersion = Volatile.Read(ref _clearVersion);
                        if (currentClearVersion != clearVersion)
                        {
                            clearVersion = currentClearVersion;
                            pending.Clear();
                        }

                        while (pending.Count < frameBytes && _audioWriteBuffer.TryDequeue(out byte[]? dataChunk))
                        {
                            pending.AddRange(dataChunk);
                        }
                        if (pending.Count == 0) break;

                        double aheadMs = bufferedUntilMs - clock.Elapsed.TotalMilliseconds;
                        if (aheadMs > MaxBufferedMs)
                        {
                            await Task.Delay((int)Math.Ceiling(aheadMs - MaxBufferedMs), cancellationToken);
                            continue;
                        }

                        int size = Math.Min(frameBytes, pending.Count);
                        byte[] frame = pending.GetRange(0, size).ToArray();
                        int writeResult = -1;
                        for (int attempt = 1; attempt <= MaxWriteAttempts && writeResult != 1; attempt++)
                        {
                            if (!IsAudioPathActive || cancellationToken.IsCancellationRequested) break;
                            if (attempt > 1) await Task.Delay(5, cancellationToken);
                            writeResult = _audioSerialPort.WriteBytes(frame, 100);
                        }

                        if (!IsAudioPathActive)
                        {
                            await LogEvent(ModemLogTypeEnum.Error, "Audio Write: Port closed unexpectedly during write.");
                            return;
                        }

                        pending.RemoveRange(0, size);
                        if (writeResult == 1)
                        {
                            bufferedUntilMs = Math.Max(bufferedUntilMs, clock.Elapsed.TotalMilliseconds) + (double)size / bytesPerMs;
                        }
                        else if (!cancellationToken.IsCancellationRequested)
                        {
                            await LogEvent(ModemLogTypeEnum.Error, $"Audio Write: dropped {size} bytes after {MaxWriteAttempts} attempts (returned {writeResult}).");
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Normal cancellation
            }
            catch (ObjectDisposedException)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Audio Write: Semaphore disposed during operation.");
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Audio Write: Unhandled loop exception: {ex.Message}");
            }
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
                _audioWriteBuffer.Clear();
                Interlocked.Increment(ref _clearVersion);
                return true;
            }
            catch (Exception ex) {
                await LogEvent(ModemLogTypeEnum.Error, $"Error clearing audio buffer: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> SetAudioSampleRateAsync(int sampleRate)
        {
            if (sampleRate != 8000 && sampleRate != 16000)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Unsupported sample rate: {sampleRate}. Only 8000 or 16000 Hz supported.");
                return false;
            }

            if (sampleRate == 8000 && AudioSampleRate == 16000)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Cannot change sample rate from 16k to 8k.");
                return false;
            }

            if (_isReadingAudio || _isWritingAudio)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Cannot change sample rate while audio is active.");
                return false;
            }

            if (sampleRate == AudioSampleRate) return true;

            string sampleRateParam = sampleRate == 16000 ? "1" : "0"; // 0=8k, 1=16k
            var (success, _) = await _commandProcessor.SendCommandAsync($"AT+CPCMFRM={sampleRateParam}");
            if (success)
            {
                AudioSampleRate = sampleRate;
            }
            else
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Failed to set audio sample rate to {sampleRate} Hz.");
            }

            return success;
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
                    OnAudioDataReceived = null;

                    // Signal instance cancellation
                    _instanceCts.Cancel();

                    // Stop any active processing (this handles task cancellation and port closing)
                    StopAudioProcessingAsync().GetAwaiter().GetResult();

                    // Dispose Semaphore and CTS
                    _writeBufferSemaphore.Dispose();
                    _instanceCts.Dispose();
                    _callAudioCts?.Dispose(); // Dispose call-specific CTS if it exists
                }
                _disposed = true;
            }
        }
    }
}
