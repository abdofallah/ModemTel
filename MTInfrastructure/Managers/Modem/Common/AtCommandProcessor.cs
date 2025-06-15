using MTCore.Entities.Modem.Events;
using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem.Manager;
using Microsoft.Extensions.Logging;
using SerialPortInternal = Serialib_Port.SerialPort;
using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using MTCore.Interfaces.Modem;
using MTInfrastructure.Helpers;
using MongoDB.Driver;


namespace MTInfrastructure.Managers.Modem.Common
{
    public class AtCommandProcessor : ICommandProcessor
    {
        private readonly SerialPortInternal _serialPort;
        private readonly ILogger _systemLogger;
        private IModemLogger? _modemLogger;
        private readonly ModemSettings _settings;
        private readonly ConcurrentQueue<ModemATCommandData> _commandQueue;
        private readonly ConcurrentQueue<ModemCommandTransaction> _transactionQueue;
        private readonly CancellationTokenSource _cts;
        private Task? _processingTask;
        private bool _disposed;
        private bool _isProcessingTransaction;

        // Events
        public event EventHandler<CallEventArgs>? OnIncomingCall; // Not used directly here, handled in parsing
        public event EventHandler<MessageEventArgs>? OnIncomingMessage;
        public event EventHandler<DtmfEventArgs>? OnDtmfReceived;
        public event EventHandler<UssdEventArgs>? OnUssdResponse;
        public event EventHandler<NetworkEventArgs>? OnNetworkStateChanged; // Not used directly here
        public event EventHandler<object?>? OnVoiceCallBeginRecieved;
        public event EventHandler<object?>? OnVoiceCallEndRecieved;

        // Properties
        public bool IsPortOpen => _serialPort.IsOpen;
        public AtCommandProcessor(
            ILogger systemLogger,
            ModemSettings settings
        )
        {
            _systemLogger = systemLogger;
            _settings = settings;

            _serialPort = new SerialPortInternal();

            _commandQueue = new ConcurrentQueue<ModemATCommandData>();
            _transactionQueue = new ConcurrentQueue<ModemCommandTransaction>();
            _cts = new CancellationTokenSource();
        }

        public void SetModemLogger(IModemLogger modemLogger)
        {
            _modemLogger = modemLogger;
        }

        public async Task<bool> OpenPortAsync()
        {
            if (IsPortOpen) return true;

            try
            {
                return _serialPort.Open(_settings.AtPort, 115200);
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error opening AT port {_settings.AtPort}: {ex.Message}");
                return false;
            }
        }

        public void ClosePort()
        {
            if (IsPortOpen)
            {
                try
                {
                    _serialPort.Close();
                }
                catch (Exception ex) 
                {
                    _systemLogger.LogError(ex, $"Error closing AT port {_settings.AtPort}.");
                }
            }
        }

        public void Start()
        {
            if (_processingTask == null || _processingTask.IsCompleted)
            {
                _processingTask = Task.Run(ProcessCommandQueueAsync);
            }
        }

        public bool WriteToSerialPort(string data)
        {
            if (!IsPortOpen)
            {
                _systemLogger.LogWarning($"Attempted to write to closed AT port {_settings.AtPort}.");
                return false;
            }

            byte[] commandBuffer = Encoding.UTF8.GetBytes(data + "\r\n");

            try
            {
                // WriteBytes returns 1 on success, 0, -1 etc on failture
                return _serialPort.WriteBytes(commandBuffer, _settings.CommandTimeoutMs) == 1;
            }
            catch (Exception ex)
            {
                LogEvent(ModemLogTypeEnum.Error, $"Error writing to AT port {_settings.AtPort}: {ex.Message}").FireAndForget(_systemLogger);
                return false;
            }
        }

        public async Task<(bool success, List<string> response)> SendCommandAsync(
            string command,
            List<string>? successResponses = null,
            List<string>? failureResponses = null,
            uint timeout = 1000,
            bool isMultiLine = false,
            bool disableLogging = false,
            string commandSource = "system")
        {
            var atCommand = CreateCommand(
                command,
                successResponses,
                failureResponses,
                timeout,
                isMultiLine,
                disableLogging,
                commandSource
            );

            return await SendCommandAsync(atCommand);
        }
        public async Task<(bool success, List<string> response)> SendCommandAsync(ModemATCommandData atCommand)
        {
            _commandQueue.Enqueue(atCommand);
            return await atCommand.WaitForResponse();
        }

        public ModemATCommandData CreateCommand(
            string command,
            List<string>? successResponses = null,
            List<string>? failureResponses = null,
            uint timeout = 1000,
            bool isMultiLine = false,
            bool disableLogging = false,
            string commandSource = "system")
        {
            return new ModemATCommandData(
                command,
                successResponses ?? ICommandProcessor.DefaultSuccessResponses,
                failureResponses ?? ICommandProcessor.DefaultFailureResponses,
                timeout,
                isMultiLine,
                disableLogging,
                commandSource);
        }

        public async Task<(bool success, List<List<string>> responses)> ExecuteTransactionAsync(ModemCommandTransaction transaction)
        {
            if (transaction == null || transaction.Commands.Count == 0)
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


        public readonly ModemATCommandData KeepAliveCommand = new ModemATCommandData("AT", ICommandProcessor.DefaultSuccessResponses, ICommandProcessor.DefaultFailureResponses, 500, false, true);
        private async Task ProcessCommandQueueAsync()
        {
            while (!_cts.Token.IsCancellationRequested)
            {
                try
                {
                    if (!IsPortOpen)
                    {
                        await LogEvent(ModemLogTypeEnum.Warning, "AT Port is not open. Attempting to reopen...");
                        if (!await OpenPortAsync())
                        {
                            await LogEvent(ModemLogTypeEnum.Error, "Failed to reopen AT Port. Retrying in 5s.");
                            await Task.Delay(5000, _cts.Token);
                            continue;
                        }
                        else
                        {
                            await LogEvent(ModemLogTypeEnum.Information, "AT Port reopened successfully.");
                        }
                    }

                    // Process transactions first
                    if (!_isProcessingTransaction && _transactionQueue.TryDequeue(out var transaction))
                    {
                        await ProcessTransactionAsync(transaction);
                    }

                    // Then process individual commands
                    if (!_isProcessingTransaction && _commandQueue.TryDequeue(out var command))
                    {
                        await ExecuteCommandAsync(command);
                        continue;
                    }

                    // If queue is empty, send a keep-alive/unsolicited check command
                    if (!_isProcessingTransaction && _commandQueue.IsEmpty && _transactionQueue.IsEmpty)
                    {
                        await ExecuteCommandAsync(KeepAliveCommand);
                    }

                    // Small delay to prevent busy-waiting when idle
                    await Task.Delay(50, _cts.Token);

                }
                catch (OperationCanceledException)
                {
                    break; 
                }
                catch (Exception ex)
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"Unhandled error in command processing loop: {ex.Message} {ex.StackTrace}");
                    await Task.Delay(1000, _cts.Token);
                }
            }
            await LogEvent(ModemLogTypeEnum.Information, "Command processing task finished.");
        }

        private async Task ProcessTransactionAsync(ModemCommandTransaction transaction)
        {
            _isProcessingTransaction = true;
            bool transactionSuccess = true;

            try
            {
                foreach (var command in transaction.Commands)
                {
                    if (_cts.Token.IsCancellationRequested)
                    {
                        await LogEvent(ModemLogTypeEnum.Warning, $"Transaction {transaction.Name} cancelled during execution.");
                        transactionSuccess = false;
                        break;
                    }

                    var (success, response) = await ExecuteCommandInternalAsync(command);
                    transaction.AddCommandResponse(success, response);

                    if (!success)
                    {
                        transactionSuccess = false;
                        await LogEvent(ModemLogTypeEnum.Error, $"Transaction {transaction.Name} failed at command: {command.Command}");
                        if (transaction.StopOnFailure)
                        {
                            break;
                        }
                    }

                    // Small delay between commands in a transaction
                    await Task.Delay(50, _cts.Token);
                }

                transaction.SetResult(transactionSuccess);
            }
            catch (OperationCanceledException)
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"Transaction {transaction.Name} cancelled during execution.");
                transaction.SetResult(false);
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error executing transaction {transaction.Name}: {ex.Message}");
                transaction.SetResult(false); // Ensure result is set even on exception
            }
            finally
            {
                _isProcessingTransaction = false;
            }
        }

        private async Task ExecuteCommandAsync(ModemATCommandData command)
        {
            command.ResetResult();// in case we try to resuse ModemATCommandData
            var (success, response) = await ExecuteCommandInternalAsync(command);
            command.SetResult(success, response);
        }

        private async Task<(bool success, List<string> response)> ExecuteCommandInternalAsync(ModemATCommandData command)
        {
            if (!IsPortOpen)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Cannot execute command '{command.Command}': AT Port not open.", command);
                return (false, new List<string> { "ERROR: Port not open" });
            }

            List<string> responseLines = new List<string>();
            bool success = false;
            var ctsTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(command.Timeout + 99999)); // Add buffer to timeout
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, ctsTimeout.Token);

            try
            {
                // Clear Buffer
                // Reading aggressively might clear unsolicited responses arriving *during* the read.
                // A short delay *might* help, but isn't guaranteed. Let's try reading small chunks.
                await TryClearSerialBufferForUnsolicited(command, linkedCts.Token);

                // Send Command
                if (!WriteToSerialPort(command.Command))
                {
                    // reopen port in case of lag
                    ClosePort();
                    await OpenPortAsync();
                    await LogEvent(ModemLogTypeEnum.Error, $"Failed to write command '{command.Command}' to port.", command);
                    return (false, new List<string> { "ERROR: Write failed" });
                }

                // Read Response
                string currentLine = string.Empty;
                while (!linkedCts.Token.IsCancellationRequested)
                {
                    try
                    {
                        // Read until newline, respecting timeout
                        currentLine = _serialPort.ReadString('\n', 1024, command.Timeout).Trim();

                        if (string.IsNullOrWhiteSpace(currentLine)) continue;

                        // Check for Echo first (if not disabled by ATE0)
                        if (responseLines.Count == 0 && currentLine.Contains(command.Command))
                        {
                            // This is likely the echo, ignore it for result processing
                            continue;
                        }

                        // Check for final success/failure markers
                        bool isSuccessMarker = command.ExpectedSuccessResponses.Any(currentLine.Contains);
                        bool isFailureMarker = command.ExpectedFailureResponses.Any(currentLine.Contains);

                        if (isSuccessMarker || isFailureMarker)
                        {
                            success = isSuccessMarker;
                            responseLines.Add(currentLine);

                            await TryClearSerialBufferForUnsolicited(command, linkedCts.Token);

                            break; // Exit loop, final response found
                        }

                        // Check for Unsolicited response embedded within
                        if (await ProcessPotentialUnsolicitedAsync(currentLine, command))
                        {
                            // It was unsolicited, don't add to command response lines
                            continue;
                        }

                        // If it's not echo, final marker, or unsolicited, add it to response
                        responseLines.Add(currentLine);

                        // 5. Handle specific multi-line prompt (e.g., SMS sending '> ')
                        if (currentLine.Trim() == ">" && command.Command.StartsWith("AT+CMGS"))
                        {
                            // Don't break here, CMGS expects data + Ctrl+Z after the prompt
                            // The caller of SendCommandAsync needs to handle writing the body
                            // Set success true here? The command *itself* succeeded in giving the prompt
                            success = true;
                            break;
                        }
                    }
                    catch (OperationCanceledException) // From linkedCts
                    {
                        await LogEvent(ModemLogTypeEnum.Warning, $"Command '{command.Command}' cancelled or timed out.", command);
                        success = false;
                        break;
                    }
                    catch (Exception readEx) // Catch specific SerialPort exceptions if possible
                    {
                        await LogEvent(ModemLogTypeEnum.Error, $"Error reading response for '{command.Command}': {readEx.Message}", command);
                        success = false;
                        break;
                    }
                } // End while loop

                if (linkedCts.Token.IsCancellationRequested && !success)
                {
                    // Check if it was our timeout or external cancellation
                    if (ctsTimeout.IsCancellationRequested)
                    {
                        await LogEvent(ModemLogTypeEnum.Error, $"Command '{command.Command}' timed out. Response so far:\n{string.Join("\n", responseLines)}", command);
                    }
                    else
                    {
                        await LogEvent(ModemLogTypeEnum.Warning, $"Command '{command.Command}' cancelled externally. Response so far:\n{string.Join("\n", responseLines)}", command);
                    }
                    // Ensure success is false if cancelled before completion
                    success = false;
                }

                // Log final result
                if (success)
                {
                    await LogEvent(ModemLogTypeEnum.ATResponseSuccess, $"Success. Response:\n{string.Join("\n", responseLines)}", command);
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.ATResponseFailed, $"Failed. Response:\n{string.Join("\n", responseLines)}", command);
                }

                return (success, responseLines);

            }
            catch (OperationCanceledException)
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"Command '{command.Command}' cancelled before execution could complete.", command);
                return (false, responseLines);
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Critical error executing command '{command.Command}': {ex.Message}", command);
                try { this.ClosePort(); } catch { } // Attempt to close potentially broken port
                return (false, responseLines);
            }
            finally
            {
                ctsTimeout.Dispose();
                linkedCts.Dispose();
            }
        }
        private async Task TryClearSerialBufferForUnsolicited(ModemATCommandData? currentCommand = null, CancellationToken cancellationToken = default)
        {
            try
            {
                byte[] flushBuffer;
                do
                {
                    flushBuffer = _serialPort.ReadBytes(1024, 10);
                    if (flushBuffer.Length > 0)
                    {
                        string unsolicited = Encoding.UTF8.GetString(flushBuffer).Trim();
                        await ProcessPotentialUnsolicitedAsync(unsolicited, currentCommand);
                    }
                } while (flushBuffer.Length > 0 && !cancellationToken.IsCancellationRequested);
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"Exception during buffer flush: {ex.Message}", currentCommand);
            }
        }
        private bool IsKnownUnsolicitedPrefix(string line)
        {
            return line.StartsWith("RING") ||       // Incoming call
                   line.StartsWith("NO CARRIER") || // Often indicates call end unsolicitedly
                   line.StartsWith("+CMT:") ||    // New SMS
                   line.StartsWith("+CMTI:") ||   // New SMS location indicator
                   line.StartsWith("+CDSI:") ||   // New SMS status report indicator
                   line.StartsWith("+CLIP:") ||   // Calling line identification
                   line.StartsWith("+CRING:") ||  // Differentiated ring types
                   line.StartsWith("+CCWA:") ||  // Call waiting
                   line.StartsWith("+RXDTMF:") ||    // DTMF Received
                   line.StartsWith("+DTMF:") ||   // DTMF Received
                   line.StartsWith("+QTONEDET:") ||   // DTMF for Quectel
                   line.StartsWith("+CUSD:") ||   // USSD Response
                   line.StartsWith("+CREG:") ||   // Network registration change
                   line.StartsWith("+CGREG:") ||  // GPRS registration change
                   line.StartsWith("VOICE CALL: BEGIN") || // Simcom specific to know when call has successfuly begin
                   line.StartsWith("VOICE CALL: END") || // Simcom specific to known when call has successfuly ended
                   line.StartsWith("+QPCMV:") || // Quectel UAC status URC
                   line.StartsWith("CONNECT") || // Data connection established
                   line.StartsWith("CLOSED"); // Connection closed
        }

        private async Task<bool> ProcessPotentialUnsolicitedAsync(string text, ModemATCommandData? currentCommand = null)
        {
            // Handle potential multi-line unsolicited responses or multiple responses in one read
            var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            bool handledAny = false;

            string? smsHeader = null;

            foreach (var line in lines)
            {
                string trimmedLine = line.Trim();
                if (string.IsNullOrWhiteSpace(trimmedLine)) continue;


                // If we previously saw an SMS header, this line is the body
                if (smsHeader != null)
                {
                    await HandleSmsAsync(smsHeader, trimmedLine);
                    smsHeader = null; // Reset after handling body
                    handledAny = true;
                    continue; // Move to next line
                }


                // Check if the current line is a known unsolicited response START
                if (IsKnownUnsolicitedPrefix(trimmedLine))
                {
                    handledAny = true; // Mark that we found something

                    // --- Specific Handlers ---
                    if (trimmedLine.StartsWith("RING") || trimmedLine.StartsWith("+CLIP:") || trimmedLine.StartsWith("+CRING:"))
                    {
                        await HandleRingAsync(trimmedLine);
                    }
                    else if (trimmedLine.StartsWith("VOICE CALL: BEGIN"))
                    {
                        OnVoiceCallBeginRecieved?.Invoke(this, null);
                        await LogEvent(ModemLogTypeEnum.Unsolicited, "URC: Voice Call Begin");
                    }
                    else if (trimmedLine.StartsWith("VOICE CALL: END"))
                    {
                        // Could be call end or command failure, context matters. Assume unsolicited end here.
                        OnVoiceCallEndRecieved?.Invoke(this, null);
                        await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: Call End ({trimmedLine})");
                    }
                    else if (trimmedLine.StartsWith("NO CARRIER"))
                    {
                        // nothing??
                    }
                    else if (trimmedLine.StartsWith("+CMT:")) // SMS header, expect body next
                    {
                        smsHeader = trimmedLine; // Store header, wait for next line (body)
                                                 // Log is handled in HandleSmsAsync
                    }
                    else if (trimmedLine.StartsWith("+CMTI:")) // SMS index indicator
                    {
                        await HandleSmsNotificationAsync(trimmedLine);
                    }
                    else if (trimmedLine.StartsWith("+DTMF:") || trimmedLine.StartsWith("+RXDTMF:"))
                    {
                        await HandleDtmfAsync(trimmedLine);
                    }
                    else if (trimmedLine.StartsWith("+QTONEDET:"))
                    {
                        await HandleQuectelDtmfAsync(trimmedLine);
                    }
                    else if (trimmedLine.StartsWith("+CUSD:"))
                    {
                        await HandleUssdAsync(trimmedLine);
                    }
                    else if (trimmedLine.StartsWith("+QPCMV:")) // Quectel UAC URC
                    {
                        // Handle Quectel UAC status if needed later
                        await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: Quectel PCM Status: {trimmedLine}");
                    }
                    else
                    {
                        // Log other recognized URCs
                        await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: {trimmedLine}");
                    }
                }
                else if (currentCommand != null && (currentCommand.ExpectedSuccessResponses.Any(trimmedLine.Contains) || currentCommand.ExpectedFailureResponses.Any(trimmedLine.Contains)))
                {
                    // This line is part of the command response, not unsolicited
                    handledAny = false; // Reset if we hit a command response line
                }
                else
                {
                    handledAny = false; // Assume it's part of command response for now
                }
            }
            return handledAny;
        }

        private async Task HandleRingAsync(string line)
        {
            await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: Incoming Call {line}");
        }

        private async Task HandleSmsNotificationAsync(string line)
        {
            // +CMTI: "<mem>",<index>
            var match = Regex.Match(line, @"\+CMTI: ""([^""]+)"",(\d+)");
            if (match.Success)
            {
                string mem = match.Groups[1].Value;
                int index = int.Parse(match.Groups[2].Value);
                // Trigger reading the specific message? Or just notify?
                // Often paired with +CMT for immediate content delivery anyway.
                await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: New SMS Stored at {mem}[{index}]");
                // Optionally trigger OnIncomingMessage with null content?
                // OnIncomingMessage?.Invoke(this, new MessageEventArgs("unknown", null, index));
            }
            else
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"Could not parse CMTI: {line}");
            }
        }

        private async Task HandleSmsAsync(string headerLine, string bodyLine)
        {
            // +CMT: "<number>",["<alpha>"],"<timestamp>"[,<fo>,<pid>,<dcs>,<sca>,<tosca>,<length>]
            // Body follows on the next line
            string phoneNumber = "unknown";
            try
            {
                var match = Regex.Match(headerLine, @"\+CMT: ""([^""]+)"""); // Simplified extraction
                if (match.Success)
                {
                    phoneNumber = match.Groups[1].Value;
                }

                OnIncomingMessage?.Invoke(this, new MessageEventArgs(phoneNumber, bodyLine.Trim()));
                await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: SMS Received from {phoneNumber}");
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error handling incoming SMS URC: {ex.Message} (Header: {headerLine}, Body: {bodyLine})");
            }
        }

        private async Task HandleDtmfAsync(string line)
        {
            // +DTMF: <digit> (or might be sequence depending on modem/config)
            try
            {
                var parts = line.Split(':');
                if (parts.Length > 1)
                {
                    var digit = parts[1].Trim();
                    if (!string.IsNullOrEmpty(digit))
                    {
                        OnDtmfReceived?.Invoke(this, new DtmfEventArgs(digit));
                        await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: DTMF Received: {digit}");
                    }
                }
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error handling DTMF URC: {ex.Message} (Line: {line})");
            }
        }

        private async Task HandleQuectelDtmfAsync(string line)
        {
            try
            {
                var parts = line.Split(':');
                if (parts.Length > 1)
                {
                    var digit = parts[1].Trim();
                    var asciiToText = System.Text.Encoding.ASCII.GetString(new ReadOnlySpan<byte>((byte)int.Parse(digit))).Trim();
                    if (!string.IsNullOrEmpty(asciiToText))
                    {
                        OnDtmfReceived?.Invoke(this, new DtmfEventArgs(asciiToText));
                        await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: DTMF Received: {asciiToText}");
                    }
                }
            }
            catch
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error handling Quectel DTMF URC: {line}");
            }
        }

        private async Task HandleUssdAsync(string line)
        {
            // +CUSD: <m>[,<str>,<dcs>]
            // m=0: No further action required (network terminated)
            // m=1: Further user action required (reply/cancel)
            // m=2: USSD terminated by network
            // m=4: Network initiated USSD request
            // m=5: USSD terminated by OS
            try
            {
                var match = Regex.Match(line, @"\+CUSD: (\d)(?:,""([^""]*)""(?:,(\d+))?)?");
                if (match.Success)
                {
                    int m = int.Parse(match.Groups[1].Value);
                    string message = match.Groups[2].Success ? match.Groups[2].Value : string.Empty;
                    // int? dcs = match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : (int?)null; // Data Coding Scheme

                    bool sessionActive = (m == 1); // Session typically stays active if m=1

                    OnUssdResponse?.Invoke(this, new UssdEventArgs(message, sessionActive));
                    await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: USSD Response (m={m}): {message}");
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Warning, $"Could not parse CUSD: {line}");
                }
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error handling USSD URC: {ex.Message} (Line: {line})");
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
                    OnVoiceCallBeginRecieved = null;
                    OnVoiceCallEndRecieved = null;
                    OnNetworkStateChanged = null;
                    OnUssdResponse = null;
                    OnDtmfReceived = null;
                    OnIncomingMessage = null;
                    OnIncomingCall = null;

                    _cts.Cancel(); // Signal tasks to stop

                    // Wait briefly for processing task to finish
                    try
                    {
                        _processingTask?.Wait(TimeSpan.FromSeconds(2));
                    }
                    catch (OperationCanceledException) { /* Expected */ }
                    catch (AggregateException ae) when (ae.InnerExceptions.Any(e => e is OperationCanceledException)) { /* Expected */ }
                    catch (Exception ex)
                    {
                        _systemLogger.LogError(ex, "Error waiting for command processor task during dispose.");
                    }

                    ClosePort(); // Close the serial port

                    _cts.Dispose(); // Dispose cancellation token source
                }
                _disposed = true;
            }
        }
    }
}