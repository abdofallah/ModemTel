using IqraCore.Entities.Modem;
using IqraCore.Entities.Modem.Events;
using Microsoft.Extensions.Logging;
using Serialib_Port;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace IqraInfrastructure.Managers.Modem
{
    public class ModemManager : IDisposable
    {
        private readonly ILogger<ModemManager> _logger;
        private readonly SerialPort _serialPort;
        private SerialPort? _audioSerialPort;
        private readonly byte[] _audioBuffer = new byte[1024];
        private string _imei;
        private readonly string _atPort;
        private readonly string _audioPort;
        private readonly ConcurrentQueue<ModemATCommandData> _commandQueue;
        private readonly CancellationTokenSource _cts;
        private Task? _processingTask;
        private Task? _audioProcessingTask;
        private Task? _monitoringTask;
        private ModemStateEnum _currentState;
        private bool _isUssdSessionActive;
        private bool _isAudioEnabled;
        private bool _disposed;

        // Events
        public event EventHandler<CallEventArgs>? OnIncomingCall;
        public event EventHandler<MessageEventArgs>? OnIncomingMessage;
        public event EventHandler<NetworkEventArgs>? OnNetworkStateChanged;
        public event EventHandler<ModemStateEventArgs>? OnStateChanged;
        public event EventHandler<AudioDataEventArgs>? OnAudioDataReceived;
        public event EventHandler<DtmfEventArgs>? OnDtmfReceived;
        public event EventHandler<UssdEventArgs>? OnUssdResponse;

        // Properties
        public bool IsInitialized { get; private set; }
        public bool IsEnabled { get; private set; }
        public bool IsInCall { get; private set; }
        public bool IsPortOpened { get; private set; }
        public bool IsAudioPortOpened { get; private set; }
        public string NetworkOperator { get; private set; } = string.Empty;
        public int SignalStrength { get; private set; }
        public ModemSimStatusEnum SimState { get; private set; }
        public ModemStateEnum State => _currentState;
        public bool IsDtmfEnabled { get; private set; }
        public string IMEI => _imei;
        public bool IsAudioEnabled => _isAudioEnabled;
        public int AudioSampleRate { get; private set; } = 8000;
        public int AudioBitsPerSample { get; private set; } = 16;
        public int AudioChannels { get; private set; } = 1; 

        public ModemManager(
            string atPort,
            string audioPort)
        {
            using ILoggerFactory factory = LoggerFactory.Create(builder => builder.AddConsole());
            _logger = factory.CreateLogger<ModemManager>();
            _atPort = atPort;
            _audioPort = audioPort;
            _serialPort = new SerialPort();
            _commandQueue = new ConcurrentQueue<ModemATCommandData>();
            _cts = new CancellationTokenSource();
            _currentState = ModemStateEnum.Initializing;
        }


        // Core Methods
        public async Task<bool> Initialize()
        {
            try
            {
                _logger.LogInformation("Initializing modem {IMEI}", _imei);

                if (!_serialPort.Open(_atPort, 115200))
                {
                    _logger.LogError("Failed to open serial port for modem {IMEI}", _imei);
                    return false;
                }

                IsPortOpened = true;

                StartProcessingTasks();

                // Initial AT Commands sequence
                if (!(await SendCommand("AT")).success) // Basic AT test
                {
                    _logger.LogError("Basic AT test failed for modem {IMEI}", _imei);
                    return false;
                }

                if (!(await SendCommand("ATE1")).success) // Enable echo
                {
                    _logger.LogError("Failed to enable echo for modem {IMEI}", _imei);
                    return false;
                }

                // Get modem information
                await UpdateModemInformation();
                await UpdateSimStatus();
                await UpdateNetworkOperator();
                await UpdateSignalStrength();

                // Initialize audio after basic modem initialization
                if (!await InitializeAudio())
                {
                    _logger.LogError("Failed to initialize audio for modem {IMEI}", _imei);
                    return false;
                }

                IsInitialized = true;
                UpdateState(ModemStateEnum.Ready);
                _logger.LogInformation("Modem {IMEI} initialized successfully", _imei);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error initializing modem {IMEI}", _imei);
                UpdateState(ModemStateEnum.Error);
                return false;
            }
        }

        // Audio Control Methods
        private async Task<bool> InitializeAudio()
        {
            try
            {
                if (_audioSerialPort != null)
                {
                    _logger.LogWarning("Audio already initialized for modem {IMEI}", _imei);
                    return true;
                }

                _audioSerialPort = new SerialPort();
                if (!_audioSerialPort.Open(_audioPort, 115200))
                {
                    _logger.LogError("Failed to open audio port for modem {IMEI}", _imei);
                    return false;
                }

                IsAudioPortOpened = true;

                // Configure audio parameters
                if (!await ConfigureAudioParameters())
                {
                    _logger.LogError("Failed to configure audio parameters for modem {IMEI}", _imei);
                    return false;
                }

                _isAudioEnabled = true;
                StartAudioProcessing();
                _logger.LogInformation("Audio initialized for modem {IMEI}", _imei);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error initializing audio for modem {IMEI}", _imei);
                return false;
            }
        }

        private async Task<bool> ConfigureAudioParameters()
        {
            try
            {
                // Disable Audio by default
                if (!(await SendCommand("AT+CPCMREG=0,1")).success)
                    return false;

                // Set sample rate to 16k bit
                if (!(await SendCommand("AT+CPCMFRM=1")).success)
                    return false;

                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error configuring audio parameters for modem {IMEI}", _imei);
                return false;
            }
        }

        // Audio Processing
        private void StartAudioProcessing()
        {
            _audioProcessingTask = Task.Run(ProcessAudioStream);
        }

        private async Task ProcessAudioStream()
        {
            while (!_cts.Token.IsCancellationRequested && _isAudioEnabled)
            {
                try
                {
                    if (_audioSerialPort == null || !IsInCall)
                    {
                        await Task.Delay(100, _cts.Token);
                        continue;
                    }

                    // Modified ReadBytes call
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
                    _logger.LogError(ex, "Error processing audio stream for modem {IMEI}", _imei);
                    await Task.Delay(1000, _cts.Token); // Delay before retry
                }
            }
        }

        public async Task<bool> SendAudioData(byte[] data)
        {
            if (!_isAudioEnabled || _audioSerialPort == null || !IsInCall)
            {
                _logger.LogWarning("Cannot send audio data: Audio not enabled or not in call");
                return false;
            }

            try
            {
                int bytesSent = _audioSerialPort.WriteBytes(data);
                return bytesSent == data.Length;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending audio data for modem {IMEI}", _imei);
                return false;
            }
        }

        public async Task<bool> SetAudioVolume(int volume)
        {
            if (volume < 0 || volume > 100)
            {
                _logger.LogWarning("Invalid volume level: {Volume}", volume);
                return false;
            }

            try
            {
                // Convert 0-100 range to modem's volume range (usually 0-5)
                int modemVolume = (volume * 5) / 100;
                return (await SendCommand($"AT+CLVL={modemVolume}")).success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error setting audio volume for modem {IMEI}", _imei);
                return false;
            }
        }

        // Command Queue Processing
        private void StartProcessingTasks()
        {
            _processingTask = Task.Run(ProcessCommandQueue);
            _monitoringTask = Task.Run(MonitorModemStatus);
        }

        private async Task ProcessCommandQueue()
        {
            while (!_cts.Token.IsCancellationRequested)
            {
                try
                {
                    if (_commandQueue.TryDequeue(out var command))
                    {
                        await ExecuteCommand(command);
                    }
                    await Task.Delay(100, _cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error processing command queue for modem {IMEI}", _imei);
                }
            }
        }

        private async Task ExecuteCommand(ModemATCommandData command)
        {
            try
            {
                _serialPort.FlushReceiver();
                _serialPort.WriteString(command.Command + "\r\n");

                var responseLines = new List<string>();

                if (command.IsMultiLine)
                {
                    var firstLine = _serialPort.ReadString('\n', 1024, (uint)command.Timeout);

                    // Check for unsolicited responses
                    if (!string.IsNullOrEmpty(firstLine))
                    {
                        CheckForUnsolicitedResponse(firstLine);
                    }

                    if (firstLine.Contains("NATIVERROR"))
                    {
                        command.SetResult(false, responseLines);
                        return;
                    }

                    // Check if the first line is the echo
                    if (firstLine.Contains(command.Command))
                    {
                        // Skip the echo line and start reading response
                        firstLine = _serialPort.ReadString('\n', 1024, (uint)command.Timeout);
                        if (!string.IsNullOrEmpty(firstLine))
                        {
                            CheckForUnsolicitedResponse(firstLine);
                        }

                        if (firstLine.Contains("NATIVERROR"))
                        {
                            command.SetResult(false, responseLines);
                            return;
                        }
                    }

                    // Add first line if it's not empty and not an unsolicited response
                    if (!string.IsNullOrWhiteSpace(firstLine) && !IsUnsolicitedResponse(firstLine))
                    {
                        responseLines.Add(firstLine.Trim());
                    }

                    if (firstLine.Contains("+CME ERROR:"))
                    {
                        command.SetResult(false, responseLines);
                        return;
                    }

                    // Keep reading until we get "OK" or "ERROR"
                    while (true)
                    {
                        var line = _serialPort.ReadString('\n', 1024, (uint)command.Timeout);
                        if (string.IsNullOrWhiteSpace(line))
                            continue;

                        if (line.Contains("NATIVERROR"))
                        {
                            command.SetResult(false, responseLines);
                            return;
                        }

                        // Check for unsolicited responses
                        CheckForUnsolicitedResponse(line);

                        line = line.Trim();
                        if (line.Contains("OK") || line.Contains("READY"))
                        {
                            command.SetResult(true, responseLines);
                            return;
                        }
                        else if (line.Contains("ERROR"))
                        {
                            command.SetResult(false, responseLines);
                            return;
                        }

                        // Only add the line if it's not an unsolicited response
                        if (!IsUnsolicitedResponse(line))
                        {
                            responseLines.Add(line);
                        }
                    }
                }
                else
                {
                    var response = _serialPort.ReadString('\n', 1024, (uint)command.Timeout);

                    // Check for unsolicited responses
                    if (!string.IsNullOrEmpty(response))
                    {
                        CheckForUnsolicitedResponse(response);
                    }

                    if (response.Contains("NATIVERROR"))
                    {
                        command.SetResult(false, responseLines);
                        return;
                    }

                    var success = false;

                    if (response.Contains(command.Command))
                    {
                        response = _serialPort.ReadString('\n', 1024, (uint)command.Timeout);
                        if (!string.IsNullOrEmpty(response))
                        {
                            CheckForUnsolicitedResponse(response);
                        }
                        if (response.Contains("NATIVERROR"))
                        {
                            command.SetResult(false, responseLines);
                            return;
                        }
                        success = response.Contains("OK") || response.Contains("READY");
                    }
                    else
                    {
                        success = response.Contains("OK") || response.Contains("READY");
                    }

                    command.SetResult(success, responseLines);

                    if (!success)
                    {
                        _logger.LogWarning("Command {Command} failed for modem {IMEI}. Response: {Response}",
                            command.Command, _imei, response);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error executing command {Command} for modem {IMEI}",
                    command.Command, _imei);
                command.SetResult(false);
            }
        }

        // Call Management
        public async Task<bool> AnswerCall()
        {
            if (IsInCall)
            {
                _logger.LogWarning("Cannot answer call: Already in call");
                return false;
            }

            try
            {
                var success = (await SendCommand("ATA")).success;
                if (success)
                {
                    IsInCall = true;
                    UpdateState(ModemStateEnum.InCall);
                    _logger.LogInformation("Call answered");
                }
                return success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error answering call");
                return false;
            }
        }

        public async Task<bool> EndCall()
        {
            try
            {
                var success = (await SendCommand("ATH")).success;
                if (success)
                {
                    IsInCall = false;
                    UpdateState(ModemStateEnum.Ready);
                    _logger.LogInformation("Call ended");
                }
                return success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error ending call");
                return false;
            }
        }

        public async Task<bool> MakeCall(string phoneNumber)
        {
            if (IsInCall)
            {
                _logger.LogWarning("Cannot make call to {PhoneNumber}: Already in call", phoneNumber);
                return false;
            }

            if (_currentState != ModemStateEnum.Ready)
            {
                _logger.LogWarning("Cannot make call to {PhoneNumber}: Modem not ready", phoneNumber);
                return false;
            }

            try
            {
                // ATD command for voice call (semicolon at end for voice call)
                var success = (await SendCommand($"ATD{phoneNumber};")).success;
                if (success)
                {
                    IsInCall = true;
                    UpdateState(ModemStateEnum.InCall);
                    _logger.LogInformation("Call initiated to {PhoneNumber}", phoneNumber);
                }
                return success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error making call to {PhoneNumber}", phoneNumber);
                return false;
            }
        }

        // Message Management
        public async Task<bool> SendMessage(string phoneNumber, string message)
        {
            if (_currentState != ModemStateEnum.Ready)
            {
                _logger.LogWarning("Cannot send SMS: Modem not ready");
                return false;
            }

            try
            {
                // Set SMS text mode
                if (!(await SendCommand("AT+CMGF=1")).success)
                {
                    _logger.LogError("Failed to set SMS text mode");
                    return false;
                }

                // Send message command
                if (!(await SendCommand($"AT+CMGS=\"{phoneNumber}\"", 5000)).success)
                {
                    _logger.LogError("Failed to initiate SMS sending");
                    return false;
                }

                // Send message content (must end with Ctrl+Z = 0x1A)
                _serialPort.WriteString(message + "\x1A");

                // Wait for response
                var response = _serialPort.ReadString('\n', 1024, 10000);
                var success = response.Contains("OK");

                if (success)
                {
                    _logger.LogInformation("SMS sent to {PhoneNumber}", phoneNumber);
                }
                else
                {
                    _logger.LogError("Failed to send SMS to {PhoneNumber}", phoneNumber);
                }

                return success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending SMS to {PhoneNumber}", phoneNumber);
                return false;
            }
        }

        public async Task<List<ModemSmsData>> ReadMessages(bool unreadOnly = false)
        {
            var messages = new List<ModemSmsData>();

            try
            {
                // Set SMS text mode
                if (!(await SendCommand("AT+CMGF=1")).success)
                {
                    _logger.LogError("Failed to set SMS text mode");
                    return messages;
                }

                // Read messages
                var command = unreadOnly ? "AT+CMGL=\"REC UNREAD\"" : "AT+CMGL=\"ALL\"";
                var atCommand = new ModemATCommandData(command, 10000);
                _commandQueue.Enqueue(atCommand);
                var result = await atCommand.WaitForResponse();

                if (result.success)
                {
                    var response = result.response[0];

                    messages.AddRange(ParseSmsResponse(response));
                    return messages;
                }

                return messages;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading SMS messages");
                return messages;
            }
        }

        public async Task<bool> DeleteMessage(int index)
        {
            try
            {
                var success = (await SendCommand($"AT+CMGD={index}")).success;
                if (success)
                {
                    _logger.LogInformation("Deleted SMS at index {Index}", index);
                }
                return success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting SMS at index {Index}", index);
                return false;
            }
        }

        public async Task<bool> DeleteAllMessages()
        {
            try
            {
                // Delete all messages (1,4 means delete all messages)
                var success = (await SendCommand("AT+CMGD=1,4")).success;
                if (success)
                {
                    _logger.LogInformation("Deleted all SMS messages");
                }
                return success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting all SMS messages");
                return false;
            }
        }

        // DTMF Methods
        public async Task<bool> EnableDtmf()
        {
            try
            {
                // Enable DTMF detection
                var success = (await SendCommand("AT+DDET=1")).success;
                if (success)
                {
                    IsDtmfEnabled = true;
                    _logger.LogInformation("DTMF detection enabled for modem {IMEI}", _imei);
                }
                return success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error enabling DTMF detection for modem {IMEI}", _imei);
                return false;
            }
        }

        public async Task<bool> DisableDtmf()
        {
            try
            {
                var success = (await SendCommand("AT+DDET=0")).success;
                if (success)
                {
                    IsDtmfEnabled = false;
                    _logger.LogInformation("DTMF detection disabled for modem {IMEI}", _imei);
                }
                return success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error disabling DTMF detection for modem {IMEI}", _imei);
                return false;
            }
        }

        public async Task<bool> SendDtmf(string digits)
        {
            if (!IsInCall)
            {
                _logger.LogWarning("Cannot send DTMF: Not in call");
                return false;
            }

            try
            {
                // Send DTMF tones
                var success = (await SendCommand($"AT+VTS=\"{digits}\"")).success;
                if (success)
                {
                    _logger.LogInformation("DTMF tones sent: {Digits}", digits);
                }
                return success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending DTMF tones: {Digits}", digits);
                return false;
            }
        }

        // USSD Methods
        public async Task<bool> SendUssdCode(string code)
        {
            if (_isUssdSessionActive)
            {
                _logger.LogWarning("Cannot send USSD code: Session already active");
                return false;
            }

            try
            {
                // Set GSM character set
                await SendCommand("AT+CSCS=\"GSM\"");

                // Send USSD code
                var success = (await SendCommand($"AT+CUSD=1,\"{code}\"", 30000)).success;
                if (success)
                {
                    _isUssdSessionActive = true;
                    _logger.LogInformation("USSD code sent: {Code}", code);
                }
                return success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending USSD code: {Code}", code);
                return false;
            }
        }

        public async Task<bool> CancelUssdSession()
        {
            if (!_isUssdSessionActive)
                return true;

            try
            {
                var success = (await SendCommand("AT+CUSD=2")).success;
                if (success)
                {
                    _isUssdSessionActive = false;
                    _logger.LogInformation("USSD session cancelled for modem {IMEI}", _imei);
                }
                return success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error cancelling USSD session for modem {IMEI}", _imei);
                return false;
            }
        }

        // SIM Management
        public async Task<bool> EnterPin(string pin)
        {
            return (await SendCommand($"AT+CPIN=\"{pin}\"")).success;
        }

        // Modem Control
        public async Task<bool> UpdateModemInformation()
        {
            try
            {
                var (success, response) = await SendCommand("ATI", 5000, true);
                if (!success || response == null)
                    return false;

                var lines = response;
                if (lines.Count == 0)
                    return false;

                var info = new ModemInformationData();
                string? currentManufacturer = null;

                foreach (var line in lines)
                {
                    if (line.StartsWith("Manufacturer:"))
                    {
                        currentManufacturer = line.Replace("Manufacturer:", "").Trim();
                        info.Manufacturer = currentManufacturer;
                    }
                    else if (line == "INCORPORATED" && !string.IsNullOrEmpty(currentManufacturer))
                    {
                        info.Manufacturer += " INCORPORATED";
                    }
                    else if (line.StartsWith("Model:"))
                    {
                        info.Model = line.Replace("Model:", "").Trim();
                    }
                    else if (line.StartsWith("Revision:"))
                    {
                        info.Revision = line.Replace("Revision:", "").Trim();
                    }
                    else if (line.StartsWith("IMEI:"))
                    {
                        info.IMEI = line.Replace("IMEI:", "").Trim();
                        _imei = info.IMEI;
                    }
                    else if (line.StartsWith("+GCAP:"))
                    {
                        var caps = line.Replace("+GCAP:", "").Trim();
                        info.Capabilities = caps.Split(',').Select(c => c.Trim()).ToList();
                    }
                }

                if (string.IsNullOrEmpty(_imei))
                {
                    _logger.LogError("Failed to get IMEI from modem response");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating modem information");
                return false;
            }
        }

        public async Task<bool> Enable()
        {
            if (IsEnabled)
                return true;

            try
            {
                // Enable radio functionality
                var success = (await SendCommand("AT+CFUN=1")).success;
                if (success)
                {
                    IsEnabled = true;
                    UpdateState(ModemStateEnum.Ready);
                    _logger.LogInformation("Modem {IMEI} enabled", _imei);
                }
                return success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error enabling modem {IMEI}", _imei);
                return false;
            }
        }

        public async Task<bool> Disable()
        {
            if (!IsEnabled)
                return true;

            try
            {
                // Disable radio functionality
                var success = (await SendCommand("AT+CFUN=0")).success;
                if (success)
                {
                    IsEnabled = false;
                    UpdateState(ModemStateEnum.Disabled);
                    _logger.LogInformation("Modem {IMEI} disabled", _imei);
                }
                return success;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error disabling modem {IMEI}", _imei);
                return false;
            }
        }

        public async Task<bool> Restart()
        {
            try
            {
                _logger.LogInformation("Restarting modem {IMEI}", _imei);

                // Reset the modem
                var success = (await SendCommand("AT+CFUN=1,1", 10000)).success;
                if (success)
                {
                    // Wait for modem to restart
                    await Task.Delay(5000);

                    // Re-initialize
                    return await Initialize();
                }
                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error restarting modem {IMEI}", _imei);
                return false;
            }
        } 

        public async Task<bool> ClosePort()
        {
            if (!IsPortOpened) return true;

            try
            {
                _logger.LogInformation("Closing serial port for modem {IMEI}", _imei);
                _serialPort.Close();
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error closing serial port for modem {IMEI}", _imei);
                return false;
            }
        }

        public async Task<bool> CloseAudioPort()
        {
            if (!IsAudioPortOpened || _audioSerialPort == null) return true;

            try
            {
                _logger.LogInformation("Closing serial audio port for modem {IMEI}", _imei);
                _audioSerialPort.Close();
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error closing serial audio port for modem {IMEI}", _imei);
                return false;
            }
        }

        // Helper Methods
        private async Task<(bool success, List<string>? response)> SendCommand(string command, int timeout = 1000, bool isMultiLine = false)
        {
            var atCommand = new ModemATCommandData(command, timeout, isMultiLine);
            _commandQueue.Enqueue(atCommand);
            return await atCommand.WaitForResponse();
        }

        private bool IsUnsolicitedResponse(string line)
        {
            return line.Contains("RING") ||
                   line.Contains("NO CARRIER") ||
                   line.Contains("+CMT:") ||
                   line.Contains("+DTMF:") ||
                   line.Contains("+CUSD:");
        }

        private void CheckForUnsolicitedResponse(string line)
        {
            if (IsUnsolicitedResponse(line))
            {
                HandleUnsolicitedResponse(line);
            }
        }

        private void HandleUnsolicitedResponse(string response)
        {
            // Handle incoming call notification: RING
            if (response.Contains("RING"))
            {
                var phoneNumber = ExtractPhoneNumber(response);
                OnIncomingCall?.Invoke(this, new CallEventArgs(phoneNumber));
                _logger.LogInformation("Incoming call from {PhoneNumber}", phoneNumber);
            }

            // Handle call end: NO CARRIER
            if (response.Contains("NO CARRIER"))
            {
                IsInCall = false;
                UpdateState(ModemStateEnum.Ready);
                _logger.LogInformation("Call ended (carrier dropped)");
            }

            // Handle new SMS notification: +CMT
            if (response.Contains("+CMT:"))
            {
                try
                {
                    var lines = response.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length >= 2)
                    {
                        var header = lines[0];
                        var message = lines[1];
                        var phoneNumber = ExtractPhoneNumberFromSmsHeader(header);

                        OnIncomingMessage?.Invoke(this, new MessageEventArgs(phoneNumber, message));
                        _logger.LogInformation("New SMS from {PhoneNumber}", phoneNumber);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error handling incoming SMS notification");
                }
            }

            // Handle DTMF detection
            if (response.Contains("+DTMF:"))
            {
                try
                {
                    // Format: +DTMF: X where X is the digit
                    var digit = response.Split(':')[1].Trim();
                    OnDtmfReceived?.Invoke(this, new DtmfEventArgs(digit));
                    _logger.LogDebug("DTMF digit received: {Digit}", digit);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error handling DTMF response");
                }
            }

            // Handle USSD response
            if (response.Contains("+CUSD:"))
            {
                try
                {
                    // Format: +CUSD: n,\"message\",dcs
                    var match = Regex.Match(response, @"\+CUSD: \d,""([^""]+)""");
                    if (match.Success)
                    {
                        var message = match.Groups[1].Value;
                        _isUssdSessionActive = false;
                        OnUssdResponse?.Invoke(this, new UssdEventArgs(message));
                        _logger.LogInformation("USSD response received: {Message}", message);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error handling USSD response");
                }
            }
        }

        private string ExtractPhoneNumber(string response)
        {
            try
            {
                if (response.Contains("+CLIP:"))
                {
                    var match = Regex.Match(response, @"\""([\+\d]+)\""");
                    if (match.Success)
                    {
                        return match.Groups[1].Value;
                    }
                }
                return "unknown";
            }
            catch
            {
                return "unknown";
            }
        }

        private void UpdateState(ModemStateEnum newState)
        {
            if (_currentState != newState)
            {
                _currentState = newState;
                OnStateChanged?.Invoke(this, new ModemStateEventArgs(newState));
            }
        }

        private async Task MonitorModemStatus()
        {
            while (!_cts.Token.IsCancellationRequested)
            {
                try
                {
                    // Periodic status updates
                    if (_currentState == ModemStateEnum.Ready)
                    {
                        await UpdateSimStatus();
                        await UpdateSignalStrength();
                        await UpdateNetworkOperator();
                    }

                    await Task.Delay(1000, _cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error monitoring modem {IMEI}", _imei);
                }
            }
        }

        private List<ModemSmsData> ParseSmsResponse(string response)
        {
            var messages = new List<ModemSmsData>();
            var lines = response.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

            ModemSmsData? currentMessage = null;

            foreach (var line in lines)
            {
                if (line.StartsWith("+CMGL:"))
                {
                    // New message header
                    currentMessage = ParseSmsHeader(line);
                    if (currentMessage != null)
                    {
                        messages.Add(currentMessage);
                    }
                }
                else if (currentMessage != null && !line.Contains("OK"))
                {
                    // Message content
                    currentMessage.Message = line.Trim();
                }
            }

            return messages;
        }

        private ModemSmsData? ParseSmsHeader(string header)
        {
            try
            {
                var parts = header.Split(',');
                if (parts.Length >= 5)
                {
                    var index = int.Parse(parts[0].Replace("+CMGL:", "").Trim());
                    var status = parts[1].Trim('"');
                    var phoneNumber = parts[2].Trim('"');
                    var timestamp = ParseSmsTimestamp(parts[4] + "," + parts[5].TrimEnd('"'));

                    return new ModemSmsData
                    {
                        Index = index,
                        PhoneNumber = phoneNumber,
                        Timestamp = timestamp,
                        IsRead = status != "REC UNREAD"
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing SMS header: {Header}", header);
            }
            return null;
        }

        private DateTime ParseSmsTimestamp(string timestamp)
        {
            try
            {
                var parts = timestamp.Split(',');
                var date = parts[0].Trim('"');
                var time = parts[1].Split('+')[0];

                return DateTime.ParseExact(
                    $"{date} {time}",
                    "yy/MM/dd HH:mm:ss",
                    CultureInfo.InvariantCulture
                );
            }
            catch
            {
                return DateTime.UtcNow;
            }
        }

        private string ExtractPhoneNumberFromSmsHeader(string header)
        {
            // Example format: +CMT: "+1234567890",,
            try
            {
                var match = Regex.Match(header, @"\""([\+\d]+)\""");
                if (match.Success)
                {
                    return match.Groups[1].Value;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error extracting phone number from SMS header");
            }
            return "unknown";
        }

        private async Task UpdateNetworkOperator()
        {
            if (SimState == ModemSimStatusEnum.NotInserted || SimState == ModemSimStatusEnum.Error)
            {
                return;
            }

            try
            {
                var atCommand = new ModemATCommandData("AT+COPS?", 5000, true);
                _commandQueue.Enqueue(atCommand);
                var result = await atCommand.WaitForResponse();

                if (result.success)
                {
                    var response = result.response[0];
                    if (response.Contains("+COPS:"))
                    {
                        // Format: +COPS: <mode>[,<format>,<oper>]
                        var match = Regex.Match(response, @"\+COPS: \d,\d,""(.+)""");
                        if (match.Success)
                        {
                            var newOperator = match.Groups[1].Value;
                            if (newOperator != NetworkOperator)
                            {
                                NetworkOperator = newOperator;
                                OnNetworkStateChanged?.Invoke(this, new NetworkEventArgs(NetworkOperator, SignalStrength));
                            }
                        }
                    }
                }
                
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating network operator for modem {IMEI}", _imei);
            }
        }

        private async Task UpdateSignalStrength()
        {
            if (SimState == ModemSimStatusEnum.NotInserted || SimState == ModemSimStatusEnum.Error)
            {
                return;
            }

            try
            {
                var atCommand = new ModemATCommandData("AT+CSQ", 1000, true);
                _commandQueue.Enqueue(atCommand);
                var result = await atCommand.WaitForResponse();

                if (result.success)
                {
                    string response = result.response[0];
                    if (response.Contains("+CSQ:"))
                    {
                        // Format: +CSQ: <rssi>,<ber>
                        var match = Regex.Match(response, @"\+CSQ: (\d+),");
                        if (match.Success)
                        {
                            var rssi = int.Parse(match.Groups[1].Value);
                            var newSignalStrength = CalculateSignalStrength(rssi);
                            if (newSignalStrength != SignalStrength)
                            {
                                SignalStrength = newSignalStrength;
                                OnNetworkStateChanged?.Invoke(this, new NetworkEventArgs(NetworkOperator, SignalStrength));
                            }
                        }
                    }
                }               
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating signal strength for modem {IMEI}", _imei);
            }
        }

        private int CalculateSignalStrength(int rssi)
        {
            // Convert RSSI to percentage (0-31 scale to 0-100)
            if (rssi == 99) return 0; // 99 means no signal
            return Math.Min(100, (rssi * 100) / 31);
        }

        private async Task UpdateSimStatus()
        {
            try
            {
                var atCommand = new ModemATCommandData("AT+CPIN?", 1000, true);
                _commandQueue.Enqueue(atCommand);
                var result = await atCommand.WaitForResponse();

                if (result.response != null && result.response.Count > 0)
                {
                    var response = result.response[0];

                    var newStatus = ParseSimStatus(response);
                    if (newStatus != SimState)
                    {
                        SimState = newStatus;
                        // Could add a specific event for SIM state changes if needed
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating SIM status for modem {IMEI}", _imei);
                SimState = ModemSimStatusEnum.Error;
            }
        }

        private ModemSimStatusEnum ParseSimStatus(string response)
        {
            if (response.Contains("+CPIN: READY"))
                return ModemSimStatusEnum.Ready;
            if (response.Contains("SIM PIN required"))
                return ModemSimStatusEnum.PinRequired;
            if (response.Contains("SIM PUK required"))
                return ModemSimStatusEnum.PukRequired;
            if (response.Contains("SIM not inserted"))
                return ModemSimStatusEnum.NotInserted;
            return ModemSimStatusEnum.Error;
        }

        public async Task DisposeAsync()
        {
            if (!_disposed)
            {
                _currentState = ModemStateEnum.Disabled;

                _logger.LogInformation("Disposing modem {IMEI}", _imei);

                _disposed = true;
                _cts.Cancel();

                if (_processingTask != null)
                {
                    try
                    {
                        await _processingTask.WaitAsync(TimeSpan.FromSeconds(5));
                        _logger.LogInformation("Modem {IMEI} processing task completed", _imei);
                    }
                    catch (TimeoutException)
                    {
                        _logger.LogWarning("Modem {IMEI} processing task timeout during disposal", _imei);
                    }
                }

                if (_monitoringTask != null)
                {
                    try
                    {
                        await _monitoringTask.WaitAsync(TimeSpan.FromSeconds(5));
                        _logger.LogInformation("Modem {IMEI} monitoring task completed", _imei);
                    }
                    catch (TimeoutException)
                    {
                        _logger.LogWarning("Modem {IMEI} monitoring task timeout during disposal", _imei);
                    }
                }

                if (_audioProcessingTask != null)
                {
                    try
                    {
                        await _audioProcessingTask.WaitAsync(TimeSpan.FromSeconds(5));
                        _logger.LogInformation("Modem {IMEI} audio processing task completed", _imei);
                    }
                    catch (TimeoutException)
                    {
                        _logger.LogWarning("Modem {IMEI} audio processing task timeout during disposal", _imei);
                    }
                }

                _serialPort?.Dispose();
                _audioSerialPort?.Dispose();
                _cts.Dispose();

                _logger.LogInformation("Modem {IMEI} disposed", _imei);
            }
        }

        public void Dispose()
        {
            DisposeAsync().GetAwaiter().GetResult();
        }
    }
}
