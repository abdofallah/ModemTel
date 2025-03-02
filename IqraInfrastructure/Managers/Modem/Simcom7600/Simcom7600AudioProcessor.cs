using IqraCore.Entities.Modem.Events;
using IqraCore.Entities.Modem.Log;
using IqraCore.Entities.Modem.Manager;
using Serialib_Port;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace IqraInfrastructure.Managers.Modem.Simcom7600
{
    public class Simcom7600AudioProcessor : IDisposable
    {
        private readonly SerialPort _audioSerialPort;
        private readonly ModemLogger _logger;
        private readonly Simcom7600CommandProcessor _commandProcessor;
        private readonly ModemSettings _settings;
        private readonly byte[] _audioBuffer;
        private readonly CancellationTokenSource _cts;
        private Task? _audioProcessingTask;
        private bool _isAudioPortOpen;
        private bool _isAudioEnabled;
        private bool _disposed;

        private CancellationTokenSource _callAudioCTS;

        // Events
        public event EventHandler<AudioDataEventArgs>? OnAudioDataReceived;

        // Properties
        public bool IsAudioPortOpen => _isAudioPortOpen && _audioSerialPort.IsOpen;
        public bool IsAudioEnabled => _isAudioEnabled;
        public int AudioSampleRate { get; private set; }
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
            _audioSerialPort = new SerialPort();
            _audioBuffer = new byte[settings.AudioBufferSize];
            _cts = new CancellationTokenSource();

            AudioSampleRate = settings.AudioSampleRate;
            AudioBitsPerSample = settings.AudioBitsPerSample;
            AudioChannels = settings.AudioChannels;
        }

        public bool OpenAudioPort()
        {
            if (IsAudioPortOpen) return true;

            _isAudioPortOpen = _audioSerialPort.Open(_settings.AudioPort, (uint)_settings.SerialBaudRate);
            return _isAudioPortOpen;
        }

        public void CloseAudioPort()
        {
            if (_isAudioPortOpen)
            {
                _audioSerialPort.Close();
                _isAudioPortOpen = false;
            }
        }

        public async Task<bool> InitializeAudio()
        {
            try
            {
                if (!OpenAudioPort())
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
                if (!(await _commandProcessor.SendCommand("AT+CPCMREG=0,1")).success)
                    return false;

                // Set sample rate based on settings
                string sampleRateParam = AudioSampleRate == 16000 ? "1" : "0"; // 0=8k, 1=16k
                if (!(await _commandProcessor.SendCommand($"AT+CPCMFRM={sampleRateParam}")).success)
                    return false;

                return true;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error configuring audio parameters: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> EnableAudio()
        {
            if (!IsAudioPortOpen)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Warning, "Cannot enable audio: Audio port not open");
                return false;
            }

            try
            {
                // Enable PCM audio
                if (!(await _commandProcessor.SendCommand("AT+CPCMREG=1")).success)
                    return false;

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

        public async Task<bool> DisableAudio()
        {
            try
            {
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

        public bool StartAudioProcessing(CancellationTokenSource cancellationTokenSource)
        {
            if (_audioProcessingTask != null)
            {
                return false;
            }

            _callAudioCTS = cancellationTokenSource;

            _audioProcessingTask = Task.Run(ProcessAudioStream, _callAudioCTS.Token);
            return true;
        }

        public void StopAudioProcessing()
        {
            if (_audioProcessingTask == null)
            {
                return;
            }

            _callAudioCTS.Cancel();

            try
            {
                _audioProcessingTask.Wait(1000);
            }
            catch { }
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

                    var readBuffer = _audioSerialPort.ReadBytes((uint)_audioBuffer.Length, 100);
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
                    await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error processing audio stream: {ex.Message}");
                    await Task.Delay(1000, _cts.Token); // Delay before retry
                }
            }
        }

        public async Task<bool> SendAudioData(byte[] data)
        {
            if (!_isAudioEnabled || !IsAudioPortOpen)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Warning, "Cannot send audio data: Audio not enabled or port not open");
                return false;
            }

            try
            {
                int bytesSent = _audioSerialPort.WriteBytes(data);
                return bytesSent == data.Length;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error sending audio data: {ex.Message}");
                return false;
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

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _cts.Cancel();

                try
                {
                    _audioProcessingTask?.Wait(1000);
                }
                catch { }

                CloseAudioPort();
                _cts.Dispose();

                _disposed = true;
            }
        }
    }
}
