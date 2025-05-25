using Microsoft.Extensions.Logging;
using MTCore.Entities.Helpers;
using MTCore.Entities.Modem.Events;
using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem.Manager;
using MTCore.Interfaces.Modem;
using MTInfrastructure.Helpers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using SerialPortInternal = Serialib_Port.SerialPort;

namespace MTInfrastructure.Managers.Modem.Simcom7600
{
    public class Simcom7600AudioProcessor : IAudioProcessor
    {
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

                // Disable Audio by default (AT+CPCMREG=0)
                transaction.AddCommand(_commandProcessor.CreateCommand("AT+CPCMREG=0", disableLogging: true));

                // Set sample rate (AT+CPCMFRM)
                string sampleRateParam = AudioSampleRate == 16000 ? "1" : "0"; // 0=8k, 1=16k
                transaction.AddCommand(_commandProcessor.CreateCommand($"AT+CPCMFRM={sampleRateParam}", disableLogging: true));

                var (success, _) = await _commandProcessor.ExecuteTransactionAsync(transaction);
                if (!success)
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Audio parameter configuration transaction failed.");
                    //return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error configuring audio parameters: {ex.Message}");
                return false;
            }
        }
  
        private async Task<bool> EnablePcmStreamAsync()
        {
            try
            {
                var (success, response) = await _commandProcessor.SendCommandAsync("AT+CPCMREG=1");
                if (!success)
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"Failed to send AT+CPCMREG=1: response:{string.Join(", ", response)}");
                    return false;
                }

                return true;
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
                await LogEvent(ModemLogTypeEnum.Error, "Cannot start audio processing: Failed to enable PCM stream but ignoring false return.");
                //CloseAudioPort();
                //return false;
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
                        readBuffer = _audioSerialPort.ReadBytes((uint)readBuffer.Length, 100);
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
                        OnAudioDataReceived?.Invoke(this, new AudioDataEventArgs(readBuffer));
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
            const int MaxChunkSize = 16384; // Max bytes per serial write call
            // 4096 makes the audio sound way cracked, maybe try 8096 but 16384 is very smooth for now with enough buffer to stop fast
            const int TargetLatencyMs = 40; // Try to send data in chunks covering this duration
            int bytesPerSecond = AudioSampleRate * (AudioBitsPerSample / 8) * AudioChannels;
            int bytesPerLatencyPeriod = (bytesPerSecond * TargetLatencyMs) / 1000;

            var combinedBuffer = new List<byte>();
            var stopwatch = new Stopwatch();

            try
            {
                while (_isWritingAudio && !cancellationToken.IsCancellationRequested)
                {
                    await _writeBufferSemaphore.WaitAsync(cancellationToken);
                    if (!_isWritingAudio || cancellationToken.IsCancellationRequested) break;

                    stopwatch.Restart();
                    while (_audioWriteBuffer.TryDequeue(out byte[]? dataChunk) && dataChunk != null)
                    {
                        combinedBuffer.AddRange(dataChunk);

                        if (combinedBuffer.Count > bytesPerSecond || stopwatch.ElapsedMilliseconds > 100) // Limit to ~1s buffer or 100ms dequeue time
                        {
                            break;
                        }
                    }
                    stopwatch.Stop();

                    int totalBytesToWrite = combinedBuffer.Count;
                    int bytesWritten = 0;
                    stopwatch.Restart();

                    while (bytesWritten < totalBytesToWrite && !cancellationToken.IsCancellationRequested)
                    {
                        if (!IsAudioPathActive)
                        {
                            await LogEvent(ModemLogTypeEnum.Error, "Audio Write: Port closed unexpectedly during write.");
                            combinedBuffer.Clear(); // Discard remaining data
                            break; // Exit inner write loop
                        }

                        int currentChunkSize = Math.Min(MaxChunkSize, totalBytesToWrite - bytesWritten);
                        byte[] writeChunk = combinedBuffer.GetRange(bytesWritten, currentChunkSize).ToArray(); // Consider using Spans if possible later

                        try
                        {
                            // WriteBytes returns 1 on success, -1 on error/timeout
                            int writeResult = _audioSerialPort.WriteBytes(writeChunk, 100); // 100ms timeout per chunk write
                            if (writeResult == 1) // Success
                            {
                                bytesWritten += currentChunkSize;
                            }
                            else // Error or Timeout
                            {
                                await LogEvent(ModemLogTypeEnum.Error, $"Audio Write: WriteBytes failed (returned {writeResult}).");
                                // Optionally break or retry? Breaking is safer.
                                combinedBuffer.RemoveRange(0, bytesWritten); // Remove successfully written parts if any before error
                                break;
                            }
                        }
                        catch (Exception ex)
                        {
                            await LogEvent(ModemLogTypeEnum.Error, $"Audio Write: Exception writing chunk: {ex.Message}");
                            combinedBuffer.RemoveRange(0, bytesWritten);
                            break; // Stop writing this batch on other errors
                        }
                    }

                    if (bytesWritten > 0 && bytesWritten <= combinedBuffer.Count)
                    {
                        combinedBuffer.RemoveRange(0, bytesWritten);
                    }

                    if (combinedBuffer.Count > 0 && _isWritingAudio)
                    {
                        _writeBufferSemaphore.Release();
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
            finally
            {
                combinedBuffer.Clear(); // Ensure buffer is cleared on exit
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
                _audioWriteBuffer.TryDequeue(out _);
                _audioWriteBuffer.Clear();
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
