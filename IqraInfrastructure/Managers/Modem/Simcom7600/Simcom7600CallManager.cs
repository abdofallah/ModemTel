using IqraCore.Entities.Modem.Log;
using IqraCore.Entities.Modem;
using IqraCore.Entities.Modem.Events;

namespace IqraInfrastructure.Managers.Modem.Simcom7600
{
    public class Simcom7600CallManager : IDisposable
    {
        private readonly ModemLogger _logger;
        private readonly Simcom7600CommandProcessor _commandProcessor;
        private readonly Simcom7600StateManager _stateManager;
        private readonly Simcom7600AudioProcessor _audioProcessor;
        private readonly CancellationTokenSource _cts;
        private Task? _callMonitorTask;
        private bool _disposed;

        private string? _currentIncomingNumber;
        private DateTime? _ringStartTime;
        private bool _callAnswered;

        // Events with enhanced parameters
        public event EventHandler<CallEventArgs>? OnIncomingCall;
        public event EventHandler<CallEventArgs>? OnCallAnswered;
        public event EventHandler<CallEventArgs>? OnCallMissed;
        public event EventHandler<CallEventArgs>? OnCallEnded;

        // Properties
        public bool IsInCall => _stateManager.IsInCall;
        public bool IsIncomingCall => _currentIncomingNumber != null && !_callAnswered;

        public Simcom7600CallManager(
            ModemLogger logger,
            Simcom7600CommandProcessor commandProcessor,
            Simcom7600StateManager stateManager,
            Simcom7600AudioProcessor audioProcessor)
        {
            _logger = logger;
            _commandProcessor = commandProcessor;
            _stateManager = stateManager;
            _audioProcessor = audioProcessor;
            _cts = new CancellationTokenSource();

            // Start call monitoring
            StartCallMonitoring();
        }

        private void StartCallMonitoring()
        {
            if (_callMonitorTask == null || _callMonitorTask.IsCompleted)
            {
                _callMonitorTask = Task.Run(MonitorCallStatus);
            }
        }

        private async Task MonitorCallStatus()
        {
            while (!_cts.Token.IsCancellationRequested)
            {
                try
                {
                    // Check for call status using AT+CLCC
                    var result = await _commandProcessor.SendCommand("AT+CLCC", 5000, true, true);

                    if (result.success)
                    {
                        bool foundActiveCall = false;
                        bool foundIncomingCall = false;
                        string? incomingNumber = null;

                        foreach (var line in result.response)
                        {
                            if (line.StartsWith("+CLCC:"))
                            {
                                var parts = line.Split(',');
                                if (parts.Length >= 6)
                                {
                                    // Extract call state
                                    // <dir>: 0=MO, 1=MT
                                    // <stat>: 0=active, 1=held, 2=dialing, 3=alerting, 4=incoming, 5=waiting, 6=disconnect
                                    if (int.TryParse(parts[1].Trim(), out int direction) &&
                                        int.TryParse(parts[2].Trim(), out int status))
                                    {
                                        // Extract phone number if present and not empty
                                        string phoneNumber = "unknown";
                                        if (parts.Length >= 6 && parts[5].Contains("\""))
                                        {
                                            phoneNumber = parts[5].Trim('"', ' ');
                                        }

                                        // Check for incoming call (MT + incoming or waiting)
                                        if (direction == 1 && (status == 4 || status == 5))
                                        {
                                            foundIncomingCall = true;
                                            incomingNumber = phoneNumber;
                                        }

                                        // Check for active call (any active state including dialing, alerting)
                                        if (status == 0 || status == 1 || status == 2 || status == 3)
                                        {
                                            foundActiveCall = true;
                                            // If this was our incoming call, mark it as answered
                                            if (_currentIncomingNumber != null && !_callAnswered)
                                            {
                                                _callAnswered = true;
                                                OnCallAnswered?.Invoke(this, new CallEventArgs(_currentIncomingNumber));
                                                await _logger.LogEvent(ModemLogTypeEnum.Information,
                                                    $"Call from {_currentIncomingNumber} was answered");
                                            }
                                        }

                                        // Check for disconnected call
                                        if (status == 6)
                                        {
                                            // If we had an active call that is now disconnected
                                            if (_stateManager.IsInCall)
                                            {
                                                string number = _currentIncomingNumber ?? phoneNumber;
                                                OnCallEnded?.Invoke(this, new CallEventArgs(number));
                                                await _logger.LogEvent(ModemLogTypeEnum.Information,
                                                    $"Call with {number} ended");

                                                // Reset call state
                                                await ResetCallState();
                                            }
                                        }
                                    }
                                }
                            }
                        }

                        // Update the state manager
                        if (foundActiveCall && !_stateManager.IsInCall)
                        {
                            _stateManager.SetCallState(true);
                        }
                        else if (!foundActiveCall && _stateManager.IsInCall)
                        {
                            await ResetCallState();
                        }

                        // Process new incoming call
                        if (foundIncomingCall && incomingNumber != null)
                        {
                            await ProcessIncomingCall(incomingNumber);
                        }

                        // Check if an incoming call was missed
                        if (!foundIncomingCall && _currentIncomingNumber != null && !_callAnswered)
                        {
                            // Call is no longer ringing and wasn't answered
                            OnCallMissed?.Invoke(this, new CallEventArgs(_currentIncomingNumber));
                            await _logger.LogEvent(ModemLogTypeEnum.Information,
                                $"Missed call from {_currentIncomingNumber}");

                            // Reset call state
                            _currentIncomingNumber = null;
                            _ringStartTime = null;
                        }
                    }

                    // Check for ring timeout (optional)
                    if (_ringStartTime.HasValue && !_callAnswered)
                    {
                        TimeSpan ringDuration = DateTime.Now - _ringStartTime.Value;
                        if (ringDuration.TotalSeconds > 60) // Assuming 1 minute ring timeout
                        {
                            // Call likely missed
                            OnCallMissed?.Invoke(this, new CallEventArgs(_currentIncomingNumber ?? "unknown"));
                            await _logger.LogEvent(ModemLogTypeEnum.Information,
                                $"Call from {_currentIncomingNumber} timed out");

                            // Reset call state
                            _currentIncomingNumber = null;
                            _ringStartTime = null;
                        }
                    }

                    // Use different intervals based on call state
                    int delay = (_currentIncomingNumber != null || _stateManager.IsInCall) ? 1000 : 3000;
                    await Task.Delay(delay, _cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error monitoring call status: {ex.Message}");
                    await Task.Delay(5000, _cts.Token);
                }
            }
        }

        private async Task ProcessIncomingCall(string phoneNumber)
        {
            // If this is a new incoming call
            if (_currentIncomingNumber == null)
            {
                _currentIncomingNumber = phoneNumber;
                _ringStartTime = DateTime.Now;
                _callAnswered = false;

                // Notify about incoming call
                OnIncomingCall?.Invoke(this, new CallEventArgs(phoneNumber));
                await _logger.LogEvent(ModemLogTypeEnum.Information, $"Incoming call from {phoneNumber}");
            }
        }

        private async Task ResetCallState()
        {
            if (_stateManager.IsInCall)
            {
                _stateManager.SetCallState(false);
                await _audioProcessor.DisableAudio();
            }

            _currentIncomingNumber = null;
            _ringStartTime = null;
            _callAnswered = false;
        }

        public async Task<bool> MakeCall(string phoneNumber)
        {
            if (_stateManager.IsInCall)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Warning, $"Cannot make call to {phoneNumber}: Already in call");
                return false;
            }

            if (_stateManager.State != ModemStateEnum.Ready)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Warning, $"Cannot make call to {phoneNumber}: Modem not ready");
                return false;
            }

            try
            {
                // ATD command for voice call (semicolon at end for voice call)
                var success = (await _commandProcessor.SendCommand($"ATD{phoneNumber};")).success;
                if (success)
                {
                    // Enable audio for the call
                    await _audioProcessor.EnableAudio();

                    _stateManager.SetCallState(true);
                    await _logger.LogEvent(ModemLogTypeEnum.Information, $"Call initiated to {phoneNumber}");
                }
                return success;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error making call to {phoneNumber}: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> AnswerCall()
        {
            if (!IsIncomingCall)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Warning, "Cannot answer call: No incoming call");
                return false;
            }

            try
            {
                var success = (await _commandProcessor.SendCommand("ATA")).success;
                if (success)
                {
                    // Enable audio for the call
                    await _audioProcessor.EnableAudio();

                    _callAnswered = true;
                    _stateManager.SetCallState(true);

                    OnCallAnswered?.Invoke(this, new CallEventArgs(_currentIncomingNumber ?? "unknown"));
                    await _logger.LogEvent(ModemLogTypeEnum.Information, "Call answered");
                }
                return success;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error answering call: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> EndCall()
        {
            try
            {
                var success = (await _commandProcessor.SendCommand("ATH")).success;
                if (success)
                {
                    // Reset all call state
                    await ResetCallState();
                    await _logger.LogEvent(ModemLogTypeEnum.Information, "Call ended");
                }
                return success;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error ending call: {ex.Message}");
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
                    _callMonitorTask?.Wait(1000);
                }
                catch { }

                _cts.Dispose();
            }
        }
    }
}
