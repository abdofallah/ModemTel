using IqraCore.Entities.Helpers;
using IqraCore.Entities.Modem.Events;
using IqraCore.Entities.Modem.Log;
using IqraCore.Entities.Modem.Manager;
using RJCP.IO.Ports;
using System.Collections.Concurrent;

namespace IqraInfrastructure.Managers.Modem.Simcom7600
{
    public class Simcom7600AudioProcessor : IDisposable
    {
        private readonly SerialPortStream _audioSerialPort;
        private readonly ModemLogger _logger;
        private readonly Simcom7600CommandProcessor _commandProcessor;
        private readonly ModemSettings _settings;
        private readonly CancellationTokenSource _cts;
        private Task? _audioProcessingTask;
        private bool _isAudioEnabled;
        private bool _disposed;

        private CancellationTokenSource _callAudioCTS;

        private readonly ConcurrentQueue<byte[]> _audioBuffer = new ConcurrentQueue<byte[]>();
        private readonly SemaphoreSlim _bufferSemaphore = new SemaphoreSlim(0);
        private Task? _audioWriteTask;
        private bool _isWritingAudio;
        private readonly int _bytesPerSecond;

        // Events
        public event EventHandler<AudioDataEventArgs>? OnAudioDataReceived;

        // Properties
        public bool IsAudioPortOpen => _audioSerialPort.IsOpen;
        public bool IsAudioEnabled => _isAudioEnabled;
        public int AudioSampleRate => _settings.AudioSampleRate;
        public int AudioBitsPerSample { get; private set; }
        public int AudioChannels { get; private set; }
        public bool IsAudioProcessing => _audioProcessingTask != null && !_audioProcessingTask.IsCompleted;

        public Simcom7600AudioProcessor(
            ModemLogger logger,
            Simcom7600CommandProcessor commandProcessor,
            ModemSettings settings)
        {
            _logger = logger;
            _commandProcessor = commandProcessor;
            _settings = settings;
            
            _audioSerialPort = new SerialPortStream();
            _audioSerialPort.PortName = _settings.AudioPort;
            _audioSerialPort.BaudRate = 115200;
            _audioSerialPort.Parity = Parity.None;
            _audioSerialPort.DataBits = 8;
            _audioSerialPort.StopBits = StopBits.One;
            _audioSerialPort.Handshake = Handshake.None;
            _audioSerialPort.ReadBufferSize = settings.AudioReadBufferSize;
            _audioSerialPort.WriteBufferSize = settings.AudioWriteBufferSize;
            _audioSerialPort.ReadTimeout = 3000;
            _audioSerialPort.WriteTimeout = 3000;

            _cts = new CancellationTokenSource();

            AudioBitsPerSample = settings.AudioBitsPerSample;
            AudioChannels = settings.AudioChannels;

            _bytesPerSecond = settings.AudioSampleRate * (settings.AudioBitsPerSample / 8) * settings.AudioChannels;
        }

        public async Task<bool> OpenAudioPort()
        {
            if (IsAudioPortOpen) return true;

            try
            {
                _audioSerialPort.Open();

                return true;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error opening audio port: {ex.Message}");
                return false;
            }            
        }

        public void CloseAudioPort()
        {
            if (IsAudioPortOpen)
            {
                _audioSerialPort.Close();
            }
        }

        public async Task<bool> InitializeAudio()
        {
            try
            {
                if (!(await OpenAudioPort()))
                {
                    await _logger.LogEvent(ModemLogTypeEnum.Error, "Failed to open audio port");
                    return false;
                }

                if (!await ConfigureAudioParameters())
                {
                    await _logger.LogEvent(ModemLogTypeEnum.Error, "Failed to configure audio parameters");
                    return false;
                }

                _isAudioEnabled = true;
                await _logger.LogEvent(ModemLogTypeEnum.Information, "Audio initialized successfully");
                return true;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error initializing audio: {ex.Message}");
                return false;
            }
        }

        private async Task<bool> ConfigureAudioParameters()
        {
            try
            {
                // Disable Audio by default (will be enabled during calls)
                if (!(await _commandProcessor.SendCommand("AT+CPCMREG=0")).success)
                    return false;

                // Set sample rate based on settings
                await SetModuleBitRate(_settings.AudioSampleRate);

                return true;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error configuring audio parameters: {ex.Message}");
                return false;
            }
        }
  
        private async Task<bool> EnableAudio()
        {
            if (!IsAudioPortOpen)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Warning, "Cannot enable audio: Audio port not open");
                return false;
            }

            try
            {
                await _commandProcessor.SendCommand("AT+CPCMREG=1"); // Enable PCM audio
                await _commandProcessor.SendCommand("AT+CECH=0x500");
                await _commandProcessor.SendCommand("AT+CECM=1");
                await SetModuleBitRate(16000);

                _isAudioEnabled = true;
                await _logger.LogEvent(ModemLogTypeEnum.Information, "Audio enabled");
                return true;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error enabling audio: {ex.Message}");
                return false;
            }

        }
        public async Task<bool> StartAudioProcessing(CancellationTokenSource cancellationTokenSource)
        {
            if (_audioProcessingTask != null)
            {
                return false;
            }

            _callAudioCTS = cancellationTokenSource;

            if (!(await EnableAudio())){
                return false;
            }

            _audioProcessingTask = Task.Run(ProcessAudioStream, _callAudioCTS.Token);
            return true;
        }

        private async Task<bool> DisableAudio()
        {
            try
            {
                if (_audioSerialPort.IsOpen)
                {
                    await _audioSerialPort.FlushAsync();
                }

                // Disable PCM audio
                if (!(await _commandProcessor.SendCommand("AT+CPCMREG=0,1")).success)
                    return false;

                _isAudioEnabled = false;
                await _logger.LogEvent(ModemLogTypeEnum.Information, "Audio disabled");
                return true;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error disabling audio: {ex.Message}");
                return false;
            }
        }


        public async Task StopAudioProcessing()
        {
            if (_audioProcessingTask == null && _audioWriteTask == null)
            {
                return;
            }

            _callAudioCTS.Cancel();
            _isWritingAudio = false;

            try
            {
                // Wait for tasks to complete with timeout
                var tasks = new List<Task>();
                if (_audioProcessingTask != null) tasks.Add(_audioProcessingTask);
                if (_audioWriteTask != null) tasks.Add(_audioWriteTask);

                if (tasks.Count > 0)
                {
                    await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(1000));
                }
            }
            catch { }

            // Clear any remaining data in the buffer
            while (_audioBuffer.TryDequeue(out _)) { }

            if (_audioSerialPort.IsOpen)
            {
                await _audioSerialPort.FlushAsync();
            }

            await DisableAudio();

            _audioProcessingTask = null;
        }

        private async Task ProcessAudioStream()
        {
            while (true)
            {
                if (_callAudioCTS.IsCancellationRequested || _cts.Token.IsCancellationRequested) break;

                try
                {
                    if (!IsAudioPortOpen)
                    {
                        await Task.Delay(100, _cts.Token);
                        continue;
                    }

                    byte[] buffer = new byte[_audioSerialPort.ReadBufferSize];
                    int readBufferBytes = 0;
                    try
                    {
                        readBufferBytes = await _audioSerialPort.ReadAsync(buffer, _callAudioCTS.Token);
                        Console.WriteLine($"Read {readBufferBytes} bytes from audio port");
                    }
                    catch (Exception ex)
                    {
                        if (ex.GetType() == typeof(TimeoutException))
                        {
                            await _logger.LogEvent(ModemLogTypeEnum.Error, "Timeout reading audio data: " + ex.Message);
                        }
                        else
                        {
                            await _logger.LogEvent(ModemLogTypeEnum.Error, "Error reading audio data: " + ex.Message);
                        }
                    }

                    if (readBufferBytes > 0)
                    {
                        OnAudioDataReceived?.Invoke(this, new AudioDataEventArgs(buffer));
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error processing audio stream: {ex.Message}");
                    await Task.Delay(1000, _cts.Token); // Delay before retry
                }
            }
        }

        public async Task<FunctionReturnResult> SendAudioData(byte[] data)
        {
            var result = new FunctionReturnResult();

            if (!_isAudioEnabled || !IsAudioPortOpen)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Warning, "Cannot send audio data: Audio not enabled or port not open");
                result.Code = "SendAudioData:1";
                result.Message = "Audio not enabled or port not open";
                return result;
            }

            try
            {
                // Copy data to ensure it doesn't get modified elsewhere
                byte[] dataCopy = new byte[data.Length];
                Array.Copy(data, dataCopy, data.Length);

                // Add data to buffer instead of writing directly
                _audioBuffer.Enqueue(dataCopy);

                // Signal that data is available
                _bufferSemaphore.Release();

                // Start the audio writing task if it's not already running
                if (_audioWriteTask == null || _audioWriteTask.IsCompleted)
                {
                    _isWritingAudio = true;
                    _audioWriteTask = Task.Run(ProcessAudioWriteAsync);
                }

                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error buffering audio data: {ex.Message}");
                result.Code = "SendAudioData:3";
                result.Message = "Failed to buffer audio data: " + ex.Message;
                return result;
            }
        }

        private async Task ProcessAudioWriteAsync()
        {
            try
            {
                List<byte> combinedBuffer = new List<byte>();

                while (_isWritingAudio && !_cts.Token.IsCancellationRequested && !_callAudioCTS.Token.IsCancellationRequested)
                {
                    // Wait until there's data to process
                    await _bufferSemaphore.WaitAsync(_callAudioCTS.Token);

                    // Get all available data from the queue
                    while (_audioBuffer.TryDequeue(out byte[] dataChunk))
                    {
                        combinedBuffer.AddRange(dataChunk);
                    }

                    // Constants for writing - optimized values
                    const int maxChunkSize = 4096;  // Max bytes to write at once
                    const int targetWriteSize = 8192;  // Target bytes to write per iteration
                    const double waitFactor = 0.5;  // Wait for 35% of audio duration

                    // Write data in chunks 
                    int totalBytesWritten = 0;

                    // If we have less than targetWriteSize, just write what we have
                    int bytesToWriteTotal = Math.Min(combinedBuffer.Count, targetWriteSize);

                    while (combinedBuffer.Count > 0 && totalBytesWritten < bytesToWriteTotal)
                    {
                        // Calculate size of next chunk to write
                        int bytesToWrite = Math.Min(maxChunkSize, combinedBuffer.Count);

                        // Extract chunk
                        byte[] writeBuffer = combinedBuffer.GetRange(0, bytesToWrite).ToArray();
                        combinedBuffer.RemoveRange(0, bytesToWrite);

                        // Write chunk to serial port
                        await _audioSerialPort.WriteAsync(writeBuffer, 0, writeBuffer.Length, _callAudioCTS.Token);
                        totalBytesWritten += bytesToWrite;

                        // Small delay between chunks to prevent overwhelming driver
                        if (bytesToWriteTotal > maxChunkSize)
                        {
                            await Task.Delay(3, _callAudioCTS.Token);
                        }
                    }

                    if (totalBytesWritten > 0)
                    {
                        // Calculate actual duration of audio written
                        double durationMs = (totalBytesWritten * 1000.0) / _bytesPerSecond;

                        // Wait time proportional to audio duration
                        int waitTime = (int)(durationMs * waitFactor);

                        // Only wait if we wrote a significant amount
                        if (totalBytesWritten >= targetWriteSize / 2)
                        {
                            await Task.Delay(waitTime, _callAudioCTS.Token);
                        }

                        Console.WriteLine($"Wrote {totalBytesWritten} bytes in {durationMs} ms");
                    }

                    // If we still have data in the buffer, signal for another processing cycle
                    if (combinedBuffer.Count > 0)
                    {
                        _bufferSemaphore.Release();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Normal cancellation, no need to log
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error in audio write process: {ex.Message}");
            }
        }

        public async Task<bool> SetAudioVolume(int volume)
        {
            if (volume < 0 || volume > 100)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Warning, $"Invalid volume level: {volume}");
                return false;
            }

            try
            {
                // Convert 0-100 range to modem's volume range (usually 0-5)
                int modemVolume = (volume * 5) / 100;
                return (await _commandProcessor.SendCommand($"AT+CLVL={modemVolume}")).success;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error setting audio volume: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> SetModuleBitRate(int audioSampleRate)
        {
            if (audioSampleRate != 8000 && audioSampleRate != 16000)
                return false;

            _settings.AudioSampleRate = audioSampleRate;

            string sampleRateParam = AudioSampleRate == 16000 ? "1" : "0"; // 0=8k, 1=16k
            if (!(await _commandProcessor.SendCommand($"AT+CPCMFRM={sampleRateParam}")).success)
                return false;

            return true;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _cts.Cancel();
                _isWritingAudio = false;

                try
                {
                    // Wait for tasks to complete with timeout
                    var tasks = new List<Task>();
                    if (_audioProcessingTask != null) tasks.Add(_audioProcessingTask);
                    if (_audioWriteTask != null) tasks.Add(_audioWriteTask);

                    if (tasks.Count > 0)
                    {
                        Task.WhenAny(Task.WhenAll(tasks), Task.Delay(1000)).Wait();
                    }
                }
                catch { }

                // Clean up resources
                while (_audioBuffer.TryDequeue(out _)) { }
                _bufferSemaphore.Dispose();

                CloseAudioPort();
                _cts.Dispose();

                _disposed = true;
            }
        }
    }
}
