using IqraCore.Entities.Modem.Events;
using IqraCore.Entities.Modem.Log;
using IqraCore.Entities.Modem.Manager;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Serialib_Port;
using Microsoft.Extensions.Logging;

namespace IqraInfrastructure.Managers.Modem.Simcom7600
{
    public class Simcom7600CommandProcessor : IDisposable
    {
        private readonly SerialPort _serialPort;
        private ILogger _systemLogger;
        private ModemLogger? _modemLogger;
        private readonly ModemSettings _settings;
        private readonly ConcurrentQueue<ModemATCommandData> _commandQueue;
        private readonly ConcurrentQueue<ModemCommandTransaction> _transactionQueue;
        private readonly CancellationTokenSource _cts;
        private Task? _processingTask;
        private bool _disposed;
        private bool _isPortOpen;
        private bool _isProcessingTransaction;

        // Events
        public event EventHandler<CallEventArgs>? OnIncomingCall;
        public event EventHandler<MessageEventArgs>? OnIncomingMessage;
        public event EventHandler<DtmfEventArgs>? OnDtmfReceived;
        public event EventHandler<UssdEventArgs>? OnUssdResponse;
        public event EventHandler<NetworkEventArgs>? OnNetworkStateChanged;

        // Properties
        public bool IsPortOpen => _isPortOpen && _serialPort.IsOpen;

        public Simcom7600CommandProcessor(
        ILogger systemLogger,
        ModemSettings settings)
        {
            _systemLogger = systemLogger;
            _settings = settings;
            _serialPort = new SerialPort();
            _commandQueue = new ConcurrentQueue<ModemATCommandData>();
            _transactionQueue = new ConcurrentQueue<ModemCommandTransaction>();
            _cts = new CancellationTokenSource();
        }

        public void SetModemLogger(ModemLogger modemLogger)
        {
            _modemLogger = modemLogger;
        }

        public bool OpenPort()
        {
            if (IsPortOpen) return true;

            _isPortOpen = _serialPort.Open(_settings.AtPort, (uint)_settings.SerialBaudRate);
            return _isPortOpen;
        }

        public void ClosePort()
        {
            if (_isPortOpen)
            {
                _serialPort.Close();
                _isPortOpen = false;
            }
        }

        public void Start()
        {
            if (_processingTask == null || _processingTask.IsCompleted)
            {
                _processingTask = Task.Run(ProcessCommandQueue);
            }
        }

        private async Task LogEvent(ModemLogTypeEnum type, string message, ModemATCommandData? command = null, bool isUserGenerated = false)
        {
            if (command != null && command.DisableLogging)
            {
                return;
            }

            if (_modemLogger != null)
            {
                await _modemLogger.LogEvent(type, message, command, isUserGenerated);
            }
            else
            {
                // Fall back to system logger
                switch (type)
                {
                    case ModemLogTypeEnum.Error:
                        _systemLogger.LogError($"{message}");
                        break;
                    case ModemLogTypeEnum.Warning:
                        _systemLogger.LogWarning($"{message}");
                        break;
                    default:
                        _systemLogger.LogInformation($"{message}");
                        break;
                }
            }
        }

        public bool WriteToSerialPort(string data)
        {
            if (!IsPortOpen)
                return false;

            return _serialPort.WriteString(data) > 0;
        }

        public async Task<(bool success, List<string> response)> SendCommand(
            string command,
            int timeout = -1,
            bool isMultiLine = false,
            bool disableLogging = false,
            string commandSource = "system",
            bool waitForUnsolicitedResponse = false)
        {
            if (timeout < 0)
                timeout = _settings.CommandTimeoutMs;

            var atCommand = new ModemATCommandData(
                command,
                timeout,
                isMultiLine,
                disableLogging,
                commandSource,
                waitForUnsolicitedResponse);

            _commandQueue.Enqueue(atCommand);
            return await atCommand.WaitForResponse();
        }

        public async Task<(bool success, List<List<string>> responses)> ExecuteTransaction(ModemCommandTransaction transaction)
        {
            if (transaction.Commands.Count == 0)
            {
                return (false, new List<List<string>>());
            }

            _transactionQueue.Enqueue(transaction);
            return await transaction.WaitForCompletion();
        }

        public ModemCommandTransaction CreateTransaction(string name)
        {
            return new ModemCommandTransaction(name);
        }

        private async Task ProcessCommandQueue()
        {
            while (!_cts.Token.IsCancellationRequested)
            {
                try
                {
                    // Process transactions first (they have priority)
                    if (!_isProcessingTransaction && _transactionQueue.TryDequeue(out var transaction))
                    {
                        await ProcessTransaction(transaction);
                        continue;
                    }

                    // Then process individual commands
                    if (!_isProcessingTransaction && _commandQueue.TryDequeue(out var command))
                    {
                        await ExecuteCommand(command);

                        await CheckForPendingUnsolicitedResponses(command);
                    }

                    await Task.Delay(100, _cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"Error processing command queue: {ex.Message}");
                }
            }
        }

        private async Task ProcessTransaction(ModemCommandTransaction transaction)
        {
            _isProcessingTransaction = true;
            bool transactionSuccess = true;

            try
            {
                await LogEvent(
                    ModemLogTypeEnum.Information,
                    $"Starting transaction: {transaction.Name} with {transaction.Commands.Count} commands");

                foreach (var command in transaction.Commands)
                {
                    var (success, response) = await ExecuteCommandInternal(command);
                    transaction.AddCommandResponse(success, response);

                    if (!success && transaction.StopOnFailure)
                    {
                        transactionSuccess = false;
                        await LogEvent(
                            ModemLogTypeEnum.Error,
                            $"Transaction {transaction.Name} failed at command: {command.Command}");
                        break;
                    }
                }

                transaction.SetResult(transactionSuccess);

                await LogEvent(
                    ModemLogTypeEnum.Information,
                    $"Transaction {transaction.Name} completed with status: {(transactionSuccess ? "Success" : "Failed")}");
            }
            catch (Exception ex)
            {
                await LogEvent(
                    ModemLogTypeEnum.Error,
                    $"Error executing transaction {transaction.Name}: {ex.Message}");

                transaction.SetResult(false);
            }
            finally
            {
                _isProcessingTransaction = false;
            }
        }

        private async Task ExecuteCommand(ModemATCommandData command)
        {
            var (success, response) = await ExecuteCommandInternal(command);
            command.SetResult(success, response);
        }

        private async Task<(bool success, List<string> response)> ExecuteCommandInternal(ModemATCommandData command)
        {
            await LogEvent(
                ModemLogTypeEnum.ATCommand,
                $"Executing AT Command: {command.Command}",
                command,
                command.CommandSource == "user");

            var responseLines = new List<string>();
            bool success = false;

            try
            {
                _serialPort.FlushReceiver();
                _serialPort.WriteString(command.Command + "\r\n");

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
                        await LogEvent(
                            ModemLogTypeEnum.Error,
                            $"Command failed: {string.Join("\n", responseLines)}",
                            command);

                        this.ClosePort();
                        await Task.Delay(1000);
                        this.OpenPort();

                        return (success, responseLines);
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
                            await LogEvent(
                                ModemLogTypeEnum.Error,
                                $"Command failed: {string.Join("\n", responseLines)}",
                                command);

                            this.ClosePort();
                            await Task.Delay(1000);
                            this.OpenPort();

                            return (success, responseLines);
                        }
                    }

                    // Add first line if it's not empty and not an unsolicited response
                    if (!string.IsNullOrWhiteSpace(firstLine) && !IsUnsolicitedResponse(firstLine))
                    {
                        responseLines.Add(firstLine.Trim());
                    }

                    if (firstLine.Contains("OK") || firstLine.Contains("READY"))
                    {
                        await LogEvent(
                            ModemLogTypeEnum.ATResponse,
                            string.Join("\n", responseLines),
                            command);

                        success = true;
                        return (success, responseLines);
                    }

                    if (firstLine.Contains("ERROR") || firstLine.Contains("NO CARRIER"))
                    {
                        await LogEvent(
                            ModemLogTypeEnum.Error,
                            $"Command failed: {string.Join("\n", responseLines)}",
                            command);

                        return (success, responseLines);
                    }

                    // Keep reading until we get "OK" or "ERROR"
                    while (true)
                    {
                        var line = _serialPort.ReadString('\n', 1024, (uint)command.Timeout);

                        if (string.IsNullOrWhiteSpace(line))
                            continue;

                        if (line.Contains("NATIVERROR"))
                        {
                            await LogEvent(
                                ModemLogTypeEnum.Error,
                                $"Command failed: {string.Join("\n", responseLines)}",
                                command);

                            this.ClosePort();
                            await Task.Delay(1000);
                            this.OpenPort();

                            return (success, responseLines);
                        }

                        // Check for unsolicited responses
                        await CheckForUnsolicitedResponse(line);

                        line = line.Trim();
                        if (line.Contains("OK") || line.Contains("READY"))
                        {
                            await LogEvent(
                                ModemLogTypeEnum.ATResponse,
                                string.Join("\n", responseLines),
                                command);

                            success = true;
                            return (success, responseLines);
                        }
                        else if (line.Contains("ERROR") || firstLine.Contains("NO CARRIER"))
                        {
                            await LogEvent(
                                ModemLogTypeEnum.Error,
                                $"Command failed: {string.Join("\n", responseLines)}",
                                command);

                            return (success, responseLines);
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
                        await LogEvent(
                            ModemLogTypeEnum.Error,
                            $"Command failed: {string.Join("\n", responseLines)}",
                            command);

                        this.ClosePort();
                        await Task.Delay(1000);
                        this.OpenPort();

                        return (success, responseLines);
                    }

                    if (response.Contains(command.Command))
                    {
                        response = _serialPort.ReadString('\n', 1024, (uint)command.Timeout);

                        if (!string.IsNullOrEmpty(response))
                        {
                            await CheckForUnsolicitedResponse(response);
                        }

                        if (response.Contains("NATIVERROR"))
                        {
                            await LogEvent(
                                ModemLogTypeEnum.Error,
                                $"Command failed: {string.Join("\n", responseLines)}",
                                command);

                            this.ClosePort();
                            await Task.Delay(1000);
                            this.OpenPort();

                            return (success, responseLines);
                        }

                        success = response.Contains("OK") || response.Contains("READY");
                    }
                    else
                    {
                        success = response.Contains("OK") || response.Contains("READY");
                    }


                    if (!success)
                    {
                        await LogEvent(
                            ModemLogTypeEnum.Error,
                            $"Command failed: {string.Join("\n", responseLines)}",
                            command);
                    }
                    else
                    {
                        await LogEvent(
                            ModemLogTypeEnum.ATResponse,
                            string.Join("\n", responseLines),
                            command);
                    }
                }
            }
            catch (Exception ex)
            {
                await LogEvent(
                    ModemLogTypeEnum.Error,
                    $"Command execution failed: {ex.Message}",
                    command);
            }

            return (success, responseLines);
        }

        private async Task CheckForPendingUnsolicitedResponses(ModemATCommandData command)
        {
            if (!command.WaitForUnsolicitedResponse) return;

            int tries = 0;
            int maxTries = 50;

            while (tries < maxTries && !_cts.IsCancellationRequested)
            {
                tries++;

                string? response = _serialPort.ReadString('\n', 1024, 100);
                if (string.IsNullOrWhiteSpace(response))
                {
                    _serialPort.WriteString("AT\r\n");
                    response = _serialPort.ReadString('\n', 1024, 500);

                    if (string.IsNullOrWhiteSpace(response))
                        continue;

                    if (response.Contains("NATIVERROR"))
                    {
                        this.ClosePort();
                        await Task.Delay(1000);
                        this.OpenPort();
                        continue;
                    }

                    if (response.Contains("AT"))
                        response = _serialPort.ReadString('\n', 1024, 500);

                    if (string.IsNullOrWhiteSpace(response))
                        continue;

                    if (response.Contains("NATIVERROR"))
                    {
                        this.ClosePort();
                        await Task.Delay(1000);
                        this.OpenPort();
                        continue;
                    }
                }

                await CheckForUnsolicitedResponse(response);
            }
        }

        private bool IsUnsolicitedResponse(string line)
        {
            return line.Contains("RING") ||
                   line.Contains("NO CARRIER") ||
                   line.Contains("VOICE") ||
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
                await LogEvent(ModemLogTypeEnum.Information, $"Incoming call: RING");
            }

            // Handle call end: NO CARRIER
            if (response.Contains("NO CARRIER"))
            {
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
                    await LogEvent(ModemLogTypeEnum.Error, $"Error handling incoming SMS: {ex.Message}");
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
                    await LogEvent(ModemLogTypeEnum.Error, $"Error handling DTMF: {ex.Message}");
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
                        OnUssdResponse?.Invoke(this, new UssdEventArgs(message));
                        await LogEvent(ModemLogTypeEnum.Information, $"USSD response received: {message}");
                    }
                }
                catch (Exception ex)
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"Error handling USSD response: {ex.Message}");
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
                await LogEvent(ModemLogTypeEnum.Error, $"Error extracting phone number from SMS: {ex.Message}");
            }
            return "unknown";
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _cts.Cancel();

                try
                {
                    _processingTask?.Wait(1000);
                }
                catch { }

                _cts.Dispose();
            }
        }
    }
}