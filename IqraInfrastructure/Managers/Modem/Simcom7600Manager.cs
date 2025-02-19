using IqraCore.Entities.Modem;
using IqraCore.Entities.Modem.Events;
using IqraCore.Entities.Modem.Log;
using IqraInfrastructure.Repositories.Modem;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Serialib_Port;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace IqraInfrastructure.Managers.Modem
{
    public class Simcom7600Manager : IDisposable
    {
        private readonly ModemLogsRepository _logsRepository;
        private readonly ILogger _logger;
        private readonly SerialPort _serialPort;
        private SerialPort? _audioSerialPort;
        private readonly byte[] _audioBuffer = new byte[1024];
        private string _imei;
        private readonly string _parentPort;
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
        public bool IsUSSDSessionActive => _isUssdSessionActive;
        public bool IsPortOpened { get; private set; }
        public bool IsAudioPortOpened { get; private set; }
        public string NetworkOperator { get; private set; } = string.Empty;
        public int SignalStrength { get; private set; }
        public ModemSimStateEnum SimState { get; private set; }
        public ModemStateEnum State => _currentState;
        public bool IsDtmfEnabled { get; private set; }
        public string IMEI => _imei;
        public bool IsAudioEnabled => _isAudioEnabled;
        public int AudioSampleRate { get; private set; } = 8000;
        public int AudioBitsPerSample { get; private set; } = 16;
        public int AudioChannels { get; private set; } = 1; 

        public Simcom7600Manager(
            ILogger logger,
            ModemLogsRepository logsRepository,
            string parentPort,
            string atPort,
            string audioPort)
        {
            _logger = logger;
            _logsRepository = logsRepository;
            _parentPort = parentPort;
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
                _logger.LogInformation($"Initializing modem {_parentPort}");

                if (!_serialPort.Open(_atPort, 115200))
                {
                    _logger.LogError($"Failed to open serial port for modem {_parentPort}");
                    return false;
                }

                IsPortOpened = true;

                StartProcessingTasks();

                // Initial AT Commands sequence
                if (!(await SendCommand("AT")).success) // Basic AT test
                {
                    _logger.LogError($"Basic AT test failed for modem {_parentPort}");
                    return false;
                }

                if (!(await SendCommand("ATE1")).success) // Enable echo
                {
                    _logger.LogError($"Failed to enable echo for modem {_parentPort}");
                    return false;
                }

                // Get modem information
                await UpdateModemInformation();

                // Initialize audio after basic modem initialization
                if (!await InitializeAudio())
                {
                    _logger.LogError($"Failed to initialize audio for modem {_parentPort}");
                    return false;
                }

                IsInitialized = true;
                UpdateState(ModemStateEnum.Ready);
                _logger.LogInformation($"Modem {_parentPort} initialized successfully");
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error initializing modem {_parentPort}: {ex.Message}");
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
                    await LogEvent(ModemLogTypeEnum.Warning, "Audio already initialized for modem");
                    return true;
                }

                _audioSerialPort = new SerialPort();
                if (!_audioSerialPort.Open(_audioPort, 115200))
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Failed to open audio port for modem");
                    return false;
                }

                IsAudioPortOpened = true;

                // Configure audio parameters
                if (!await ConfigureAudioParameters())
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Failed to configure audio parameters for modem");
                    return false;
                }

                _isAudioEnabled = true;
                StartAudioProcessing();
                await LogEvent(ModemLogTypeEnum.Information, "Audio initialized for modem");
                return true;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, ("Failed to initialize audio for modem:" + ex.Message));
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
                await LogEvent(ModemLogTypeEnum.Error, ("Error configuring audio parameters for modem: " + ex.Message));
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
                    await LogEvent(ModemLogTypeEnum.Error, ("Error processing audio stream for modem: " + ex.Message));
                    await Task.Delay(1000, _cts.Token); // Delay before retry
                }
            }
        }

        public async Task<bool> SendAudioData(byte[] data)
        {
            if (!_isAudioEnabled || _audioSerialPort == null || !IsInCall)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot send audio data: Audio not enabled or not in call");
                return false;
            }

            try
            {
                int bytesSent = _audioSerialPort.WriteBytes(data);
                return bytesSent == data.Length;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, ("Error sending audio data for modem: " + ex.Message));
                return false;
            }
        }

        public async Task<bool> SetAudioVolume(int volume)
        {
            if (volume < 0 || volume > 100)
            {
                await LogEvent(ModemLogTypeEnum.Warning, ("Invalid volume level: " + volume));
                return false;
            }

            try
            {
                int modemVolume = (volume * 5) / 100; // Convert 0-100 range to modem's volume range (usually 0-5)
                return (await SendCommand($"AT+CLVL={modemVolume}")).success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, ("Error setting audio volume for modem: " + ex.Message));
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

                        if (command.WaitForUnsolicitedResponse)
                        {
                            await WaitForUnsolicitedResponse();
                        }
                    }
                    await Task.Delay(100, _cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    await LogEvent(ModemLogTypeEnum.Error, ("Error processing command queue for modem: " + ex.Message));
                }
            }
        }

        private async Task ExecuteCommand(ModemATCommandData command)
        {
            await LogEvent(ModemLogTypeEnum.ATCommand, $"Executing AT Command: {command.Command}", command);

            try
            {
                _serialPort.FlushReceiver();
                _serialPort.WriteString(command.Command + "\r\n");

                var responseLines = new List<string>();

                if (command.IsMultiLine)
                {
                    string? firstLine = _serialPort.ReadString('\n', 1024, (uint)command.Timeout);

                    // Check for unsolicited responses
                    if (!string.IsNullOrEmpty(firstLine))
                    {
                        await CheckForUnsolicitedResponse(firstLine);
                    }

                    if (firstLine.Contains("NATIVERROR"))
                    {
                        await LogEvent(ModemLogTypeEnum.Error, "Command failed: " + string.Join("\n", responseLines), command);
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
                            await CheckForUnsolicitedResponse(firstLine);
                        }

                        if (firstLine.Contains("NATIVERROR"))
                        {
                            await LogEvent(ModemLogTypeEnum.Error, "Command failed: " + string.Join("\n", responseLines), command);
                            command.SetResult(false, responseLines);
                            return;
                        }
                    }

                    // Add first line if it's not empty and not an unsolicited response
                    if (!string.IsNullOrWhiteSpace(firstLine) && !IsUnsolicitedResponse(firstLine))
                    {
                        responseLines.Add(firstLine.Trim());
                    }

                    if (firstLine.Contains("OK") || firstLine.Contains("READY"))
                    {
                        await LogEvent(ModemLogTypeEnum.ATResponse, string.Join("\n", responseLines), command);
                        command.SetResult(true, responseLines);
                        return;
                    }
                    if (firstLine.Contains("ERROR"))
                    {
                        await LogEvent(ModemLogTypeEnum.Error, "Command failed: " + string.Join("\n", responseLines), command);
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
                            await LogEvent(ModemLogTypeEnum.Error, "Command failed: " + string.Join("\n", responseLines), command);
                            command.SetResult(false, responseLines);
                            return;
                        }

                        // Check for unsolicited responses
                        await CheckForUnsolicitedResponse(line);

                        line = line.Trim();
                        if (line.Contains("OK") || line.Contains("READY"))
                        {
                            await LogEvent(ModemLogTypeEnum.ATResponse, string.Join("\n", responseLines), command);
                            command.SetResult(true, responseLines);
                            return;
                        }
                        else if (line.Contains("ERROR"))
                        {
                            await LogEvent(ModemLogTypeEnum.Error, "Command failed: " + string.Join("\n", responseLines), command);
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
                        await CheckForUnsolicitedResponse(response);
                    }

                    if (response.Contains("NATIVERROR"))
                    {
                        await LogEvent(ModemLogTypeEnum.Error, "Command failed: " + string.Join("\n", responseLines), command);
                        command.SetResult(false, responseLines);
                        return;
                    }

                    var success = false;

                    if (response.Contains(command.Command))
                    {
                        response = _serialPort.ReadString('\n', 1024, (uint)command.Timeout);
                        if (!string.IsNullOrEmpty(response))
                        {
                            await CheckForUnsolicitedResponse(response);
                        }
                        if (response.Contains("NATIVERROR"))
                        {
                            await LogEvent(ModemLogTypeEnum.Error, "Command failed: " + string.Join("\n", responseLines), command);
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
                        await LogEvent(ModemLogTypeEnum.Error, "Command failed: " + string.Join("\n", responseLines), command);
                    }
                    else
                    {
                        await LogEvent(ModemLogTypeEnum.ATResponse, string.Join("\n", responseLines), command);
                    }
                }
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, ("Command failed: " + ex.Message), command);
                command.SetResult(false);
            }
        }

        private async Task WaitForUnsolicitedResponse()
        {
            int tries = 0;
            while (tries < 20 && !_cts.IsCancellationRequested)
            {
                tries += 1;

                string? tryReadLineForResponse = _serialPort.ReadString('\n', 1024, 300);
                if (string.IsNullOrEmpty(tryReadLineForResponse))
                {
                    continue;
                }

                if (tryReadLineForResponse.Contains("NATIVERROR"))
                {
                    continue;
                }

                bool hasUnsolicitedResponse = await CheckForUnsolicitedResponse(tryReadLineForResponse);
                if (hasUnsolicitedResponse)
                {
                    return;
                }
            }
            
        }

        // Call Management
        public async Task<bool> AnswerCall()
        {
            if (IsInCall)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot answer call: Already in call");
                return false;
            }

            try
            {
                var success = (await SendCommand("ATA")).success;
                if (success)
                {
                    IsInCall = true;
                    UpdateState(ModemStateEnum.InCall);
                    await LogEvent(ModemLogTypeEnum.Information, "Call answered");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, ("Error answering call: " + ex.Message));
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
                    await LogEvent(ModemLogTypeEnum.Information, "Call ended");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, ("Error ending call: " + ex.Message));
                return false;
            }
        }

        public async Task<bool> MakeCall(string phoneNumber)
        {
            if (IsInCall)
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"Cannot make call to {phoneNumber}. Already in call");
                return false;
            }

            if (_currentState != ModemStateEnum.Ready)
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"Cannot make call to {phoneNumber}. Modem not ready");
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
                    await LogEvent(ModemLogTypeEnum.Information, $"Call initiated to {phoneNumber}");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, ("Error making call to " + phoneNumber + ": " + ex.Message));
                return false;
            }
        }

        // Message Management
        public async Task<bool> SendMessage(string phoneNumber, string message)
        {
            if (_currentState != ModemStateEnum.Ready)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot send SMS: Modem not ready");
                return false;
            }

            try
            {
                // Set SMS text mode
                if (!(await SendCommand("AT+CMGF=1")).success)
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Failed to set SMS text mode");
                    return false;
                }

                // Send message command
                if (!(await SendCommand($"AT+CMGS=\"{phoneNumber}\"", 5000)).success)
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Failed to initiate SMS sending");
                    return false;
                }

                // Send message content (must end with Ctrl+Z = 0x1A)
                _serialPort.WriteString(message + "\x1A");

                // Wait for response
                var response = _serialPort.ReadString('\n', 1024, 10000);
                var success = response.Contains("OK");

                if (success)
                {
                    await LogEvent(ModemLogTypeEnum.Information, $"SMS sent to {phoneNumber}");
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"Failed to send SMS to {phoneNumber}");
                }

                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Failed to send SMS to {phoneNumber}: {ex.Message}");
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
                    await LogEvent(ModemLogTypeEnum.Error, "Failed to set SMS text mode");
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

                    messages.AddRange(await ParseSmsResponse(response));
                    return messages;
                }

                return messages;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Error reading SMS messages: " + ex.Message);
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
                    await LogEvent(ModemLogTypeEnum.Information, $"Deleted SMS at index {index}");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error deleting SMS at index {index}: {ex.Message}");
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
                    await LogEvent(ModemLogTypeEnum.Information, "Deleted all SMS messages");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Error deleting all SMS messages: " + ex.Message);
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
                    await LogEvent(ModemLogTypeEnum.Information, "DTMF detection enabled");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Error enabling DTMF detection for modem: " + ex.Message);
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
                    await LogEvent(ModemLogTypeEnum.Information, "DTMF detection disabled");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Error disabling DTMF detection for modem: " + ex.Message);
                return false;
            }
        }

        public async Task<bool> SendDtmf(string digits)
        {
            if (!IsInCall)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot send DTMF: Not in call");
                return false;
            }

            try
            {
                // Send DTMF tones
                var success = (await SendCommand($"AT+VTS=\"{digits}\"")).success;
                if (success)
                {
                    await LogEvent(ModemLogTypeEnum.Information, $"DTMF tones sent: {digits}");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error sending DTMF tones: {digits}: " + ex.Message);
                return false;
            }
        }

        // USSD Methods
        public async Task<(bool success, List<string>? response)> SendUssdCode(string code, string commandSource = "system")
        {
            if (_isUssdSessionActive)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot send USSD code: Session already active");
                return (false, null);
            }

            try
            {
                // Set GSM character set
                await SendCommand("AT+CSCS=\"GSM\"", commandSource: commandSource);

                // Send USSD code
                var response = await SendCommand($"AT+CUSD=1,\"{code}\",15", 30000, isMultiLine: true, commandSource: commandSource, waitForUnsolicitedResponse: true);
                if (response.success)
                {
                    _isUssdSessionActive = true;
                    await LogEvent(ModemLogTypeEnum.Information, $"USSD code sent: {code}");
                }
                return response;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error sending USSD code: {code}: " + ex.Message);
                return (false, null);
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
                    await LogEvent(ModemLogTypeEnum.Information, "USSD session cancelled");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Error cancelling USSD session: " + ex.Message);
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
                var (success, response) = await SendCommand("ATI", 5000, true, true);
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
                    await LogEvent(ModemLogTypeEnum.Error, "Failed to get IMEI from modem response");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Error updating modem information: " + ex.Message);
                return false;
            }
        }

        public async Task<bool> Enable()
        {
            if (IsEnabled)
                return true;

            try
            {
                await LogEvent(ModemLogTypeEnum.Information, "Enabling modem");

                // Enable radio functionality
                var success = (await SendCommand("AT+CFUN=1")).success;
                if (success)
                {
                    IsEnabled = true;
                    UpdateState(ModemStateEnum.Ready);
                    await LogEvent(ModemLogTypeEnum.Information, "Modem enabled");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Error enabling modem: " + ex.Message);
                return false;
            }
        }

        public async Task<bool> Disable()
        {
            if (!IsEnabled)
                return true;

            try
            {
                await LogEvent(ModemLogTypeEnum.Information, "Disabling modem");

                // Disable radio functionality
                var success = (await SendCommand("AT+CFUN=0")).success;
                if (success)
                {
                    IsEnabled = false;
                    UpdateState(ModemStateEnum.Disabled);
                    await LogEvent(ModemLogTypeEnum.Information, "Modem disabled");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Error disabling modem: " + ex.Message);
                return false;
            }
        }

        public async Task<bool> Restart()
        {
            try
            {
                await LogEvent(ModemLogTypeEnum.Information, "Restarting modem");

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
                await LogEvent(ModemLogTypeEnum.Error, "Error restarting modem: " + ex.Message);
                return false;
            }
        } 

        public async Task<bool> ClosePort()
        {
            if (!IsPortOpened) return true;

            try
            {
                await LogEvent(ModemLogTypeEnum.Information, "Closing serial port for modem");
                _serialPort.Close();
                return true;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Error closing serial port for modem: " + ex.Message);
                return false;
            }
        }

        public async Task<bool> CloseAudioPort()
        {
            if (!IsAudioPortOpened || _audioSerialPort == null) return true;

            try
            {
                await LogEvent(ModemLogTypeEnum.Information, "Closing serial audio port for modem");
                _audioSerialPort.Close();
                return true;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Error closing serial audio port for modem: " + ex.Message);
                return false;
            }
        }

        // Helper Methods
        public async Task<(bool success, List<string>? response)> SendCommand(string command, int timeout = 1000, bool isMultiLine = false, bool disableLogging = false, string commandSource = "system", bool waitForUnsolicitedResponse = false)
        {
            var atCommand = new ModemATCommandData(command, timeout, isMultiLine, disableLogging, commandSource, waitForUnsolicitedResponse);
            _commandQueue.Enqueue(atCommand);
            return await atCommand.WaitForResponse();
        }

        private bool IsUnsolicitedResponse(string line)
        {
            return line.Contains("RING") ||
                   line.Contains("NO CARRIER") ||
                   line.Contains("CMT:") ||
                   line.Contains("DTMF:") ||
                   line.Contains("CUSD:");
        }

        private async Task<bool> CheckForUnsolicitedResponse(string line)
        {
            bool isUnsolicited = IsUnsolicitedResponse(line);

            if (isUnsolicited)
            {
                await HandleUnsolicitedResponse(line);
            }

            return isUnsolicited;
        }

        private async Task HandleUnsolicitedResponse(string response)
        {
            // Handle incoming call notification: RING
            if (response.Contains("RING"))
            {
                var phoneNumber = ExtractPhoneNumber(response);
                OnIncomingCall?.Invoke(this, new CallEventArgs(phoneNumber));
                await LogEvent(ModemLogTypeEnum.Information, $"Incoming call from {phoneNumber}");
            }

            // Handle call end: NO CARRIER
            if (response.Contains("NO CARRIER"))
            {
                IsInCall = false;
                UpdateState(ModemStateEnum.Ready);
                await LogEvent(ModemLogTypeEnum.Information, "Call ended (carrier dropped)");
            }

            // Handle new SMS notification: +CMT
            if (response.Contains("CMT:"))
            {
                try
                {
                    var lines = response.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length >= 2)
                    {
                        var header = lines[0];
                        var message = lines[1];
                        var phoneNumber = await ExtractPhoneNumberFromSmsHeader(header);

                        OnIncomingMessage?.Invoke(this, new MessageEventArgs(phoneNumber, message));
                        await LogEvent(ModemLogTypeEnum.Information, $"New SMS from {phoneNumber}");
                    }
                }
                catch (Exception ex)
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Error handling incoming SMS notification: " + ex.Message);
                }
            }

            // Handle DTMF detection
            if (response.Contains("DTMF:"))
            {
                try
                {
                    // Format: +DTMF: X where X is the digit
                    var digit = response.Split(':')[1].Trim();
                    OnDtmfReceived?.Invoke(this, new DtmfEventArgs(digit));
                    await LogEvent(ModemLogTypeEnum.Information, $"DTMF digit received: {digit}");
                }
                catch (Exception ex)
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Error handling DTMF response: " + ex.Message);
                }
            }

            // Handle USSD response
            if (response.Contains("CUSD:"))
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
                        await LogEvent(ModemLogTypeEnum.Information, $"USSD response received: {message}");
                    }
                }
                catch (Exception ex)
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Error handling USSD response: " + ex.Message);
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
                    await LogEvent(ModemLogTypeEnum.Error, "Error monitoring modem: " + ex.Message);
                }
            }
        }

        private async Task<List<ModemSmsData>> ParseSmsResponse(string response)
        {
            var messages = new List<ModemSmsData>();
            var lines = response.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

            ModemSmsData? currentMessage = null;

            foreach (var line in lines)
            {
                if (line.StartsWith("+CMGL:"))
                {
                    // New message header
                    currentMessage = await ParseSmsHeader(line);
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

        private async Task<ModemSmsData?> ParseSmsHeader(string header)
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
                await LogEvent(ModemLogTypeEnum.Error, "Error parsing SMS header: " + ex.Message);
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

        private async Task<string> ExtractPhoneNumberFromSmsHeader(string header)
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
                await LogEvent(ModemLogTypeEnum.Error, "Error extracting phone number from SMS header: " + ex.Message);
            }
            return "unknown";
        }

        private async Task UpdateNetworkOperator()
        {
            if (SimState == ModemSimStateEnum.NotInserted || SimState == ModemSimStateEnum.Error)
            {
                return;
            }

            try
            {
                var atCommand = new ModemATCommandData("AT+COPS?", 5000, true, true);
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
                                await LogEvent(ModemLogTypeEnum.Information, "Network operator changed to: " + NetworkOperator);
                            }
                        }
                    }
                }
                
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Error updating network operator for modem: " + ex.Message);
            }
        }

        private async Task UpdateSignalStrength()
        {
            if (SimState == ModemSimStateEnum.NotInserted || SimState == ModemSimStateEnum.Error)
            {
                return;
            }

            try
            {
                var atCommand = new ModemATCommandData("AT+CSQ", 1000, true, true);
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
                                await LogEvent(ModemLogTypeEnum.Information, "Signal strength changed to: " + SignalStrength);
                            }
                        }
                    }
                }               
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Error updating signal strength for modem: " + ex.Message);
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
                var atCommand = new ModemATCommandData("AT+CPIN?", 1000, true, true);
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
                        await LogEvent(ModemLogTypeEnum.Information, "SIM status changed to: " + Enum.GetName(SimState)?.ToString());
                    }
                }
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, "Error updating SIM status for modem: " + ex.Message);
                SimState = ModemSimStateEnum.Error;
            }
        }

        private ModemSimStateEnum ParseSimStatus(string response)
        {
            if (response.Contains("+CPIN: READY"))
                return ModemSimStateEnum.Ready;
            if (response.Contains("SIM PIN required"))
                return ModemSimStateEnum.PinRequired;
            if (response.Contains("SIM PUK required"))
                return ModemSimStateEnum.PukRequired;
            if (response.Contains("SIM not inserted"))
                return ModemSimStateEnum.NotInserted;
            return ModemSimStateEnum.Error;
        }

        public async Task LogEvent(ModemLogTypeEnum type, string message, ModemATCommandData? relatedCommand = null)
        {
            if (string.IsNullOrWhiteSpace(_imei)) return;

            if (relatedCommand != null)
            {
                if (relatedCommand.DisableLogging) return;
            }

            var log = new ModemLogData
            {
                Id = Guid.NewGuid().ToString() + DateTime.UtcNow.Ticks.ToString(),
                ModemIMEI = _imei,
                Type = type,
                Message = message,
                Timestamp = DateTime.UtcNow,
            };

            if (relatedCommand != null)
            {
                log.RelatedCommand = relatedCommand.Command;

                if (relatedCommand.CommandSource == "user")
                {
                    log.IsUserGenerated = true;
                }
            }

            await _logsRepository.InsertLog(log);
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _cts.Cancel();

                _monitoringTask?.Wait();
                _processingTask?.Wait();
                _audioProcessingTask?.Wait();

                _serialPort?.Dispose();
                _audioSerialPort?.Dispose();
                _cts.Dispose();
            }
        }
    }
}
