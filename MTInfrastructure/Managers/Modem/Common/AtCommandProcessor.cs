using MTCore.Entities.Modem.Events;
using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem.Manager;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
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
        private const int SmsSilenceMs = 300;
        private const int SmsMaxWaitMs = 3000;
        private const int PromptTimeoutMs = 5000;
        private const uint PayloadReadTimeoutMs = 5000;
        private const string EndOfPayload = "\x1A";
        private const string CancelPayload = "\x1B";
        private const uint WaitCheckMs = 250;
        private const int AbortReplyMs = 1000;
        private const int EchoWaitMs = 1000;
        private const int LateReplyMs = 10000;
        private const string NoLine = "NATIVERROR: 0";
        private const int MaxWriteAttempts = 5;
        private const string NoCarrier = "NO CARRIER";

        private readonly IAtPort _serialPort;
        private readonly List<byte> _pushedBack = new List<byte>();
        private readonly ILogger _systemLogger;
        private IModemLogger? _modemLogger;
        private readonly ModemSettings _settings;
        private readonly ConcurrentQueue<ModemATCommandData> _commandQueue;
        private readonly ConcurrentQueue<ModemATCommandData> _backgroundQueue = new ConcurrentQueue<ModemATCommandData>();
        private readonly ConcurrentQueue<ModemCommandTransaction> _transactionQueue;
        private readonly CancellationTokenSource _cts;
        private readonly CancellationToken _stopToken;
        private Task? _processingTask;
        private bool _disposed;
        private bool _isProcessingTransaction;
        private long _lateReplyUntil;
        private const int StallThresholdMs = 8000;
        private volatile string _portStage = "none";
        private volatile string _currentWork = "idle";
        private long _lastProgress = Environment.TickCount64;

        // Events
        public event EventHandler<CallEventArgs>? OnIncomingCall; // Not used directly here, handled in parsing
        public event EventHandler? OnRing;
        public event EventHandler<MessageEventArgs>? OnIncomingMessage;
        public event EventHandler<SmsPart>? OnSmsPartReceived;
        public event Action<string, int>? OnSmsStored;
        public event EventHandler<DtmfEventArgs>? OnDtmfReceived;
        public event EventHandler<UssdEventArgs>? OnUssdResponse;
        public event EventHandler<NetworkEventArgs>? OnNetworkStateChanged; // Not used directly here
        public event EventHandler<object?>? OnVoiceCallBeginRecieved;
        public event EventHandler<object?>? OnVoiceCallEndRecieved;

        // Properties
        public bool IsPortOpen => _serialPort.IsOpen;
        public AtCommandProcessor(
            ILogger systemLogger,
            ModemSettings settings,
            IAtPort? port = null
        )
        {
            _systemLogger = systemLogger;
            _settings = settings;

            _serialPort = port ?? new SerialAtPort();

            _commandQueue = new ConcurrentQueue<ModemATCommandData>();
            _transactionQueue = new ConcurrentQueue<ModemCommandTransaction>();
            _cts = new CancellationTokenSource();
            _stopToken = _cts.Token;
        }

        public void SetModemLogger(IModemLogger modemLogger)
        {
            _modemLogger = modemLogger;
        }

        public async Task<bool> OpenPortAsync()
        {
            if (_disposed || _cts.IsCancellationRequested) return false;
            if (IsPortOpen) return true;

            try
            {
                return TrackPortCall("open", () => _serialPort.Open(_settings.AtPort, 115200));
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
                    TrackPortCall("close", () => { _serialPort.Close(); return true; });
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
                WatchForStallsAsync(_stopToken).FireAndForget(_systemLogger);
                _processingTask = Task.Run(async () =>
                {
                    try { await ProcessCommandQueueAsync(); }
                    finally
                    {
                        ClosePort();
                        FailPendingWork();
                    }
                });
            }
        }

        private T TrackPortCall<T>(string stage, Func<T> portCall)
        {
            Interlocked.Exchange(ref _lastProgress, Environment.TickCount64);
            _portStage = stage;
            try
            {
                return portCall();
            }
            finally
            {
                _portStage = "none";
                Interlocked.Exchange(ref _lastProgress, Environment.TickCount64);
            }
        }

        private async Task WatchForStallsAsync(CancellationToken cancellationToken)
        {
            long reportedFor = 0;
            try
            {
                while (true)
                {
                    await Task.Delay(1000, cancellationToken);
                    long last = Interlocked.Read(ref _lastProgress);
                    long stalledMs = Environment.TickCount64 - last;
                    if (stalledMs < StallThresholdMs || reportedFor == last) continue;

                    reportedFor = last;
                    _systemLogger.LogError($"[{_settings.AtPort}] AT processing stalled for {stalledMs} ms. Port call: {_portStage}, command: {_currentWork}, port open: {IsPortOpen}");
                }
            }
            catch (OperationCanceledException) { }
        }

        public bool WriteToSerialPort(string data)
        {
            return WriteRaw(data + "\r\n");
        }

        private bool WriteRaw(string data, int maxAttempts = MaxWriteAttempts)
        {
            if (!IsPortOpen)
            {
                _systemLogger.LogWarning($"Attempted to write to closed AT port {_settings.AtPort}.");
                return false;
            }

            byte[] commandBuffer = Encoding.UTF8.GetBytes(data);

            try
            {
                // WriteBytes returns 1 on success, 0, -1 etc on failture
                int writeResult = -1;
                for (int attempt = 1; attempt <= maxAttempts && writeResult == -1; attempt++)
                {
                    if (attempt > 1) Thread.Sleep(20);
                    writeResult = TrackPortCall("write", () => _serialPort.WriteBytes(commandBuffer, _settings.CommandTimeoutMs));
                }
                return writeResult == 1;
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
            atCommand.ResetResult();
            _commandQueue.Enqueue(atCommand);
            if (_cts.IsCancellationRequested) FailPendingWork();
            return await atCommand.WaitForResponse();
        }

        public async Task<(bool success, List<string> response)> SendBackgroundCommandAsync(ModemATCommandData atCommand)
        {
            atCommand.ResetResult();
            _backgroundQueue.Enqueue(atCommand);
            if (_cts.IsCancellationRequested) FailPendingWork();
            return await atCommand.WaitForResponse();
        }

        private void FailPendingWork()
        {
            while (_backgroundQueue.TryDequeue(out var background)) background.SetResult(false, new List<string> { "MODEM_UNAVAILABLE" });
            while (_transactionQueue.TryDequeue(out var transaction)) transaction.SetResult(false);
            while (_commandQueue.TryDequeue(out var command)) command.SetResult(false, new List<string> { "MODEM_UNAVAILABLE" });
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
            if (_cts.IsCancellationRequested) FailPendingWork();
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
            message = KeyPressMask.Hide(message);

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
            while (!_stopToken.IsCancellationRequested)
            {
                try
                {
                    if (!IsPortOpen)
                    {
                        await LogEvent(ModemLogTypeEnum.Warning, "AT Port is not open. Attempting to reopen...");
                        if (!await OpenPortAsync())
                        {
                            await LogEvent(ModemLogTypeEnum.Error, "Failed to reopen AT Port. Retrying in 5s.");
                            FailPendingWork();
                            await Task.Delay(5000, _stopToken);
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
                        await ExecuteCommandAsync(_backgroundQueue.TryDequeue(out var background) ? background : KeepAliveCommand);
                    }

                    // Small delay to prevent busy-waiting when idle
                    await Task.Delay(50, _stopToken);

                }
                catch (OperationCanceledException)
                {
                    break; 
                }
                catch (Exception ex)
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"Unhandled error in command processing loop: {ex.Message} {ex.StackTrace}");
                    await Task.Delay(1000, _stopToken);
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
                    if (_stopToken.IsCancellationRequested)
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
                    await Task.Delay(50, _stopToken);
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
            _currentWork = KeyPressMask.Hide(command.Command);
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
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_stopToken, ctsTimeout.Token);

            try
            {
                // Clear Buffer
                // Reading aggressively might clear unsolicited responses arriving *during* the read.
                // A short delay *might* help, but isn't guaranteed. Let's try reading small chunks.
                await TryClearSerialBufferForUnsolicited(command, linkedCts.Token);

                if (command.IsAborted) return (false, new List<string> { "ABORTED" });

                if (command.Payload != null) return await ExecutePayloadCommandAsync(command, command.Payload, linkedCts.Token);

                // Send Command
                bool isWritten = WriteRaw(command.Command + "\r\n", command.IsSentOnce ? 1 : MaxWriteAttempts);
                bool isWriteUncertain = !isWritten && command.IsSentOnce && IsPortOpen;
                if (!isWritten && !isWriteUncertain)
                {
                    if (!OperatingSystem.IsWindows()) ClosePort();
                    await OpenPortAsync();
                    await LogEvent(ModemLogTypeEnum.Error, $"Failed to write command '{command.Command}' to port.", command);
                    return (false, new List<string> { "ERROR: Write failed" });
                }

                // Read Response
                const int MaxPortRecoveries = 3;
                int portRecoveries = 0;
                string currentLine = string.Empty;
                bool isEchoSeen = false;
                bool isTimed = command.HasTotalTimeout || command.IsSentOnce;
                var clock = Stopwatch.StartNew();
                while (!linkedCts.Token.IsCancellationRequested)
                {
                    try
                    {
                        currentLine = (isTimed ? ReadWholeLine(WaitCheckMs) : ReadLine(command.Timeout)).Trim();

                        if (string.IsNullOrWhiteSpace(currentLine)) continue;

                        if (isTimed && currentLine == NoLine)
                        {
                            string? problem = command.IsAborted ? "ABORTED"
                                : !IsPortOpen ? "PORT CLOSED"
                                : isWriteUncertain && !isEchoSeen && clock.ElapsedMilliseconds >= EchoWaitMs ? "WRITE FAILED"
                                : clock.ElapsedMilliseconds >= command.Timeout ? "NO REPLY"
                                : null;
                            if (problem == null) continue;

                            if (command.HasTotalTimeout && problem != "WRITE FAILED") success = await StopWaitingAsync(command, linkedCts.Token);
                            else ExpectLateReply();
                            responseLines.Add(success ? "OK" : problem);
                            break;
                        }

                        if (currentLine.StartsWith("NATIVERROR:"))
                        {
                            bool isTimeout = currentLine == "NATIVERROR: 0";
                            if (!isTimeout && portRecoveries < MaxPortRecoveries)
                            {
                                portRecoveries++;
                                string readError = currentLine;
                                await Task.Delay(50, linkedCts.Token);
                                if (IsPortOpen || await OpenPortAsync())
                                {
                                    await LogEvent(ModemLogTypeEnum.Warning, $"AT port read failed during '{command.Command}' ({readError}). Retrying.");
                                    continue;
                                }
                            }

                            success = false;
                            responseLines.Add(currentLine);
                            break;
                        }

                        if (currentLine.StartsWith("+CMT:"))
                        {
                            await ReceiveSmsAsync(currentLine, true, isEchoSeen ? null : command.Command.Trim(), linkedCts.Token);
                            continue;
                        }

                        if (currentLine.StartsWith("+CUSD:"))
                        {
                            await ReceiveUssdAsync(currentLine, linkedCts.Token);
                            continue;
                        }

                        if (currentLine.TrimStart('\x18', '\x1A', '\x1B', '>', ' ') == command.Command.Trim()) isEchoSeen = true;

                        // Check for Echo first (if not disabled by ATE0)
                        if (responseLines.Count == 0 && currentLine.Contains(command.Command))
                        {
                            // This is likely the echo, ignore it for result processing
                            continue;
                        }

                        // Check for final success/failure markers
                        bool isSuccessMarker = IsSuccess(command, currentLine);
                        bool isFailureMarker = command.ExpectedFailureResponses.Any(currentLine.Contains);

                        bool isLateReply = Environment.TickCount64 < _lateReplyUntil;
                        if ((isSuccessMarker || isFailureMarker) && !isEchoSeen && (isWriteUncertain || isLateReply || currentLine.StartsWith(NoCarrier)))
                        {
                            if (!currentLine.StartsWith(NoCarrier)) _lateReplyUntil = 0;
                            continue;
                        }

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
                        await LogEvent(ModemLogTypeEnum.Error, $"Command '{command.Command}' timed out. Response so far:\n{KeyPressMask.DescribeResponse(responseLines, command.IsPrivate)}", command);
                    }
                    else
                    {
                        await LogEvent(ModemLogTypeEnum.Warning, $"Command '{command.Command}' cancelled externally. Response so far:\n{KeyPressMask.DescribeResponse(responseLines, command.IsPrivate)}", command);
                    }
                    // Ensure success is false if cancelled before completion
                    success = false;
                }

                // Log final result
                if (success)
                {
                    await LogEvent(ModemLogTypeEnum.ATResponseSuccess, $"Success. Response:\n{KeyPressMask.DescribeResponse(responseLines, command.IsPrivate)}", command);
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.ATResponseFailed, $"Failed. Response:\n{KeyPressMask.DescribeResponse(responseLines, command.IsPrivate)}", command);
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

        private static bool IsSuccess(ModemATCommandData command, string line)
        {
            return command.HasTotalTimeout || command.IsSentOnce ? command.ExpectedSuccessResponses.Contains(line) : command.ExpectedSuccessResponses.Any(line.Contains);
        }

        private void ExpectLateReply()
        {
            _lateReplyUntil = Environment.TickCount64 + LateReplyMs;
        }

        private async Task<bool> StopWaitingAsync(ModemATCommandData command, CancellationToken cancellationToken)
        {
            if (!WriteRaw("\r")) return false;

            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < AbortReplyMs && !cancellationToken.IsCancellationRequested)
            {
                string line = ReadWholeLine(WaitCheckMs).Trim();
                if (line.Length == 0 || line.StartsWith("NATIVERROR:")) continue;
                if (IsSuccess(command, line)) return true;
                if (command.ExpectedFailureResponses.Any(line.Contains)) return false;

                if (line.StartsWith("+CMT:")) await ReceiveSmsAsync(line, true, null, cancellationToken);
                else if (line.StartsWith("+CUSD:")) await ReceiveUssdAsync(line, cancellationToken);
                else await ProcessPotentialUnsolicitedAsync(line, command);
            }

            ExpectLateReply();
            return false;
        }

        private string ReadWholeLine(uint timeout)
        {
            var clock = Stopwatch.StartNew();
            while (!_pushedBack.Contains((byte)'\n'))
            {
                byte[] data = TrackPortCall("read line", () => _serialPort.ReadBytes(1024, 50));
                if (data.Length == 0 && clock.ElapsedMilliseconds >= timeout) return NoLine;
                _pushedBack.AddRange(data);
            }
            return ReadLine(timeout);
        }

        private string ReadLine(uint timeout)
        {
            if (_pushedBack.Count == 0) return TrackPortCall("read line", () => _serialPort.ReadString('\n', 1024, timeout));

            int end = _pushedBack.IndexOf((byte)'\n');
            int length = end >= 0 ? end + 1 : _pushedBack.Count;
            string line = Encoding.UTF8.GetString(_pushedBack.GetRange(0, length).ToArray());
            _pushedBack.RemoveRange(0, length);
            if (end >= 0) return line;

            string remainder = TrackPortCall("read line", () => _serialPort.ReadString('\n', 1024, timeout));
            return remainder.StartsWith("NATIVERROR:") ? line : line + remainder;
        }

        private byte[] ReadAvailable(uint timeout)
        {
            if (_pushedBack.Count == 0) return TrackPortCall("flush read", () => _serialPort.ReadBytes(1024, timeout));

            byte[] saved = _pushedBack.ToArray();
            _pushedBack.Clear();
            return saved;
        }

        private async Task ReceiveUssdAsync(string firstLine, CancellationToken cancellationToken)
        {
            string received = firstLine;
            var clock = Stopwatch.StartNew();
            while (!UssdMessage.IsComplete(received) && clock.ElapsedMilliseconds < SmsMaxWaitMs && !cancellationToken.IsCancellationRequested)
            {
                string line = ReadLine(1000);
                if (line.StartsWith("NATIVERROR:")) break;
                received += "\n" + line.TrimEnd('\r', '\n');
            }

            await HandleUssdAsync(received);
        }

        private async Task ReceiveSmsAsync(string header, bool isCommandPending, string? expectedEcho, CancellationToken cancellationToken)
        {
            var received = new StringBuilder();
            var clock = Stopwatch.StartNew();
            long lastDataAt = 0;
            SmsFrame? frame = null;
            int? pduLength = SmsFrame.ReadPduLength(header);

            while (frame == null)
            {
                byte[] data = ReadAvailable(50);
                if (data.Length > 0)
                {
                    received.Append(Encoding.Latin1.GetString(data));
                    lastDataAt = clock.ElapsedMilliseconds;
                    frame = pduLength == null ? SmsFrame.ReadByLength(header, received.ToString()) : SmsFrame.ReadPdu(pduLength.Value, received.ToString());
                    continue;
                }

                bool isSilent = received.Length > 0 && clock.ElapsedMilliseconds - lastDataAt >= SmsSilenceMs;
                if (isSilent || clock.ElapsedMilliseconds >= SmsMaxWaitMs || !IsPortOpen || cancellationToken.IsCancellationRequested)
                {
                    frame = SmsFrame.ReadToEnd(received.ToString(), isCommandPending, expectedEcho);
                }
            }

            _pushedBack.InsertRange(0, Encoding.Latin1.GetBytes(frame.Rest));
            if (pduLength == null) await HandleSmsAsync(header, frame.DecodeBody(header));
            else await HandleSmsPduAsync(frame.Body);
        }

        private async Task HandleSmsPduAsync(string hex)
        {
            try
            {
                var sms = SmsPdu.Read(hex);
                if (sms == null)
                {
                    await LogEvent(ModemLogTypeEnum.Warning, "An SMS arrived that could not be read.");
                    OnIncomingMessage?.Invoke(this, new MessageEventArgs("unknown", "[unreadable message]") { HasUnreadableText = true });
                }
                else if (sms.Reference == null)
                {
                    await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: SMS Received from {sms.Sender}");
                    OnIncomingMessage?.Invoke(this, new MessageEventArgs(sms.Sender, sms.Text) { HasUnreadableText = sms.HasUnreadableText });
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: SMS Received from {sms.Sender}, part {sms.PartNumber} of {sms.PartCount}");
                    OnSmsPartReceived?.Invoke(this, sms);
                }
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"An SMS could not be handled: {ex.GetType().Name}");
            }
        }

        private async Task<(bool success, List<string> response)> ExecutePayloadCommandAsync(ModemATCommandData command, string payload, CancellationToken cancellationToken)
        {
            var response = new List<string>();

            bool isCommandWritten = WriteRaw(command.Command + "\r", 1);
            if (!isCommandWritten) await LogEvent(ModemLogTypeEnum.Warning, "The write of the SMS command reported an error. Waiting for the prompt.");

            string? promptError = WaitForPrompt(cancellationToken);
            if (promptError != null)
            {
                WriteRaw(CancelPayload);
                ExpectLateReply();
                response.Add(promptError);
                await LogEvent(ModemLogTypeEnum.ATResponseFailed, $"Failed. Response:\n{promptError}", command);
                return (false, response);
            }

            bool isTextWritten = WriteRaw(payload + EndOfPayload, 1);
            if (!isTextWritten) await LogEvent(ModemLogTypeEnum.Warning, "The write of the SMS text reported an error. Waiting for the result of the modem.");

            var echoLines = new Queue<string>(payload.Split('\n').Select(CleanPayloadEcho).Where(l => l.Length > 0));
            var clock = Stopwatch.StartNew();
            bool hasReference = false;
            bool success = false;
            while (clock.ElapsedMilliseconds < command.Timeout && !cancellationToken.IsCancellationRequested)
            {
                uint remaining = (uint)Math.Max(1, command.Timeout - clock.ElapsedMilliseconds);
                string line = ReadLine(Math.Min(PayloadReadTimeoutMs, remaining)).Trim();
                if (line.StartsWith("NATIVERROR:"))
                {
                    if (IsPortOpen) continue;
                    break;
                }

                if (line.StartsWith("+CMT:"))
                {
                    await ReceiveSmsAsync(line, true, null, cancellationToken);
                    continue;
                }

                if (line.StartsWith("+CUSD:"))
                {
                    await ReceiveUssdAsync(line, cancellationToken);
                    continue;
                }

                string cleaned = CleanPayloadEcho(line);
                if (cleaned.Length == 0 || line.Contains(command.Command)) continue;
                if (!hasReference && echoLines.TryPeek(out var echo) && echo == cleaned)
                {
                    echoLines.Dequeue();
                    continue;
                }

                if (line.StartsWith("+CMGS:"))
                {
                    hasReference = true;
                    response.Add(line);
                }
                else if (line == "OK" && hasReference)
                {
                    response.Add(line);
                    success = true;
                    break;
                }
                else if (line == "ERROR" || line.StartsWith("+CMS ERROR") || line.StartsWith("+CME ERROR"))
                {
                    response.Add(line);
                    break;
                }
                else
                {
                    await ProcessPotentialUnsolicitedAsync(line, command);
                }
            }

            if (!success && !response.Any(l => l.Contains("ERROR")))
            {
                if (!isTextWritten) WriteRaw(CancelPayload);
                ExpectLateReply();
            }

            await LogEvent(success ? ModemLogTypeEnum.ATResponseSuccess : ModemLogTypeEnum.ATResponseFailed, $"{(success ? "Success" : "Failed")}. Response:\n{string.Join("\n", response)}", command);
            return (success, response);
        }

        private string? WaitForPrompt(CancellationToken cancellationToken)
        {
            string received = string.Empty;
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < PromptTimeoutMs && IsPortOpen && !cancellationToken.IsCancellationRequested)
            {
                received += Encoding.Latin1.GetString(ReadAvailable(50));

                var prompt = Regex.Match(received, @"(^|\n)> ?");
                if (prompt.Success)
                {
                    string rest = received.Substring(0, prompt.Index) + "\n" + received.Substring(prompt.Index + prompt.Length);
                    _pushedBack.InsertRange(0, Encoding.Latin1.GetBytes(rest));
                    return null;
                }

                var error = Regex.Match(received, @"(?:^|\n)(\+CM[ES] ERROR:[^\r\n]*|ERROR)\r?\n");
                if (error.Success) return error.Groups[1].Value;
            }
            return "ERROR: No prompt";
        }

        private static string CleanPayloadEcho(string line)
        {
            return line.Trim('>', ' ', '\r', '\t', '\x1A');
        }

        private async Task TryClearSerialBufferForUnsolicited(ModemATCommandData? currentCommand = null, CancellationToken cancellationToken = default)
        {
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    var data = new List<byte>(ReadAvailable(10));
                    if (data.Count == 0) break;

                    while (data[^1] != (byte)'\n' && data.Count < 8192)
                    {
                        byte[] more = ReadAvailable(20);
                        if (more.Length == 0) break;
                        data.AddRange(more);
                    }

                    var textStart = Regex.Match(Encoding.Latin1.GetString(data.ToArray()), @"(?<=^|\n)\+(CMT|CUSD):");
                    int unsolicitedLength = textStart.Success ? textStart.Index : data.Count;
                    string unsolicited = Encoding.UTF8.GetString(data.GetRange(0, unsolicitedLength).ToArray()).Trim();
                    if (unsolicited.Length > 0) await ProcessPotentialUnsolicitedAsync(unsolicited, currentCommand);
                    if (!textStart.Success) continue;

                    _pushedBack.InsertRange(0, data.Skip(unsolicitedLength));
                    string firstLine = ReadLine(500).Trim();
                    if (firstLine.StartsWith("+CMT:")) await ReceiveSmsAsync(firstLine, false, null, cancellationToken);
                    else await ReceiveUssdAsync(firstLine, cancellationToken);
                }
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

            foreach (var line in lines)
            {
                string trimmedLine = line.Trim();
                if (string.IsNullOrWhiteSpace(trimmedLine)) continue;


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
                    else if (trimmedLine.StartsWith(NoCarrier))
                    {
                        await LogEvent(ModemLogTypeEnum.Unsolicited, "URC: No Carrier");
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
            OnRing?.Invoke(this, EventArgs.Empty);
            var caller = Regex.Match(line, "^\\+CLIP:\\s*\"([^\"]*)\"");
            string text = caller.Success ? $"from {(caller.Groups[1].Length > 0 ? caller.Groups[1].Value : "a hidden number")}" : line;
            await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: Incoming Call {text}");
        }

        private async Task HandleSmsNotificationAsync(string line)
        {
            // +CMTI: "<mem>",<index>
            var match = Regex.Match(line, @"\+CMTI: ""([^""]+)"",(\d+)");
            if (match.Success)
            {
                string mem = match.Groups[1].Value;
                int index = int.Parse(match.Groups[2].Value);
                await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: New SMS Stored at {mem}[{index}]");
                OnSmsStored?.Invoke(mem, index);
            }
            else
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"Could not parse CMTI: {line}");
            }
        }

        private async Task HandleSmsAsync(string headerLine, string body)
        {
            // +CMT: "<number>",["<alpha>"],"<timestamp>"[,<fo>,<pid>,<dcs>,<sca>,<tosca>,<length>]
            // Body follows on the next line
            try
            {
                var (phoneNumber, addressType) = SmsFrame.ReadSender(headerLine);
                OnIncomingMessage?.Invoke(this, new MessageEventArgs(phoneNumber, body) { CanBePart = true });
                await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: SMS Received from {phoneNumber} (address type {addressType?.ToString() ?? "not given"})");
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error handling incoming SMS URC: {ex.Message} (Header: {headerLine})");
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
                        await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: {KeyPressMask.Count(digit.Length)} received");
                    }
                }
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"A received key press could not be handled: {ex.GetType().Name}");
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
                        await LogEvent(ModemLogTypeEnum.Unsolicited, $"URC: {KeyPressMask.Count(1)} received");
                    }
                }
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"A received key press could not be handled: {ex.GetType().Name}");
            }
        }

        private async Task HandleUssdAsync(string received)
        {
            try
            {
                var ussd = UssdMessage.Parse(received);
                if (ussd == null)
                {
                    await LogEvent(ModemLogTypeEnum.Warning, $"Could not parse CUSD: {received}");
                    return;
                }

                OnUssdResponse?.Invoke(this, new UssdEventArgs(ussd.Text, ussd.IsReplyExpected, ussd.HasNetworkText));
                await LogEvent(ModemLogTypeEnum.USSDResponse, $"USSD reply (status {ussd.Status}): {ussd.Text}");
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Error handling USSD reply: {ex.Message} ({received})");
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
                    OnSmsPartReceived = null;
            OnSmsStored = null;
                    OnIncomingCall = null;
                    OnRing = null;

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
                    FailPendingWork();

                    _cts.Dispose(); // Dispose cancellation token source
                }
                _disposed = true;
            }
        }
    }
}