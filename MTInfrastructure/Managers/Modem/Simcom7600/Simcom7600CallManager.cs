using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Events;

namespace MTInfrastructure.Managers.Modem.Simcom7600
{
    public class Simcom7600CallManager : IDisposable
    {
        private readonly ModemLogger _logger;
        private readonly Simcom7600CommandProcessor _commandProcessor;
        private readonly Simcom7600StateManager _stateManager;
        private readonly Simcom7600AudioProcessor _audioProcessor;
        private readonly CancellationTokenSource _cts;
        private Task? _callMonitorTask;
        private bool _callMonitorProcessing;
        private bool _callMonitorPaused;
        private bool _disposed;

        private string? _currentIncomingNumber;
        private string? _currentOutgoingNumber;

        private DateTime? _ringStartTime;
        private bool _callAnswered;

        // Events with enhanced parameters
        public event EventHandler<CallEventArgs>? OnIncomingCall;
        public event EventHandler<CallEventArgs>? OnCallAnswered;
        public event EventHandler<CallEventArgs>? OnCallMissed;
        public event EventHandler<CallEventArgs>? OnCallEnded;

        // Properties
        public bool IsIncomingCall => _currentIncomingNumber != null && !_callAnswered;
        public bool IsDialingCall => _currentOutgoingNumber != null && !_callAnswered;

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
        }

        public void StartCallMonitoring()
        {
            if (_callMonitorTask == null || _callMonitorTask.IsCompleted)
            {
                _callMonitorTask = Task.Run(MonitorCallStatus);
            }
        }

        private async Task MonitorCallStatus()
        {
            while (true)
            {
                if (_callMonitorPaused)
                {
                    await Task.Delay(100, _cts.Token);
                    continue;
                }

                if (_cts.Token.IsCancellationRequested)
                {
                    break;
                }

                bool shouldContinue = await UpdateCallStatus();
                if (!shouldContinue)
                {
                    break;
                }

                await Task.Delay(10, _cts.Token);
            }
        }

        public async Task<bool> UpdateCallStatus()
        {
            try
            {
                _callMonitorProcessing = true;

                // Check for call status using AT+CLCC
                var result = await _commandProcessor.SendCommand("AT+CLCC", null, null, 5000, true, true);
                if (result.success)
                {
                    bool foundActiveCall = false;
                    bool foundIncomingCall = false;
                    bool foundDialingCall = false;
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
                                    string? phoneNumber = null;
                                    if (parts.Length >= 6 && parts[5].Contains("\""))
                                    {
                                        phoneNumber = parts[5].Trim('"', ' ');
                                    }

                                    if (string.IsNullOrWhiteSpace(phoneNumber)) continue;

                                    // Outgoing call processing
                                    if (direction == 0) // MO = Mobile Originated (outgoing)
                                    {
                                        if (status == 2) // dialing
                                        {
                                            foundDialingCall = true;
                                            if (_currentOutgoingNumber == null)
                                            {
                                                // Detected a new outgoing call
                                                _currentOutgoingNumber = phoneNumber;
                                                await _logger.LogEvent(ModemLogTypeEnum.Information,
                                                    $"Detected outgoing call to {phoneNumber}");
                                            }
                                        }
                                        else if (status == 3) // alerting/ringing
                                        {
                                            foundDialingCall = true; // Still consider it "dialing" from our perspective
                                            if (_currentOutgoingNumber != null)
                                            {
                                                // Call is now ringing on recipient's end
                                                await _logger.LogEvent(ModemLogTypeEnum.Information,
                                                    $"Call to {_currentOutgoingNumber} is ringing");
                                            }
                                        }
                                        else if (status == 0) // active
                                        {
                                            foundActiveCall = true;
                                            if (_currentOutgoingNumber != null && !_callAnswered)
                                            {
                                                // Outgoing call was answered
                                                _callAnswered = true;
                                                OnCallAnswered?.Invoke(this, new CallEventArgs(_currentOutgoingNumber, ModemCallStateEnum.Active, true));
                                                await _logger.LogEvent(ModemLogTypeEnum.Information,
                                                    $"Call to {_currentOutgoingNumber} was answered");
                                            }
                                        }
                                    }
                                    else if (direction == 1)
                                    {
                                        // Check for incoming call (MT + incoming or waiting)
                                        if (status == 4 || status == 5)
                                        {
                                            foundIncomingCall = true;
                                            incomingNumber = phoneNumber;
                                        }

                                        // Already active call detection
                                        if (status == 0 || status == 1)
                                        {
                                            foundActiveCall = true;
                                            // If this was our incoming call, mark it as answered
                                            if (_currentIncomingNumber != null && !_callAnswered)
                                            {
                                                _callAnswered = true;
                                                OnCallAnswered?.Invoke(this, new CallEventArgs(_currentIncomingNumber, ModemCallStateEnum.Active, false));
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
                    }

                    // Update the state manager
                    if (foundActiveCall && !_stateManager.IsInCall)
                    {
                        _stateManager.SetInCallState(true);
                    }

                    if (!foundActiveCall && !foundDialingCall && !foundIncomingCall && _stateManager.IsInCall)
                    {
                        await ResetCallState();
                    }

                    // Process new incoming call
                    if (foundIncomingCall && incomingNumber != null && _currentIncomingNumber != incomingNumber)
                    {
                        await ProcessIncomingCall(incomingNumber);
                    }

                    // Check if an incoming call was missed
                    if (!foundIncomingCall && _currentIncomingNumber != null && !_callAnswered)
                    {
                        // Call is no longer ringing and wasn't answered
                        OnCallMissed?.Invoke(this, new CallEventArgs(_currentIncomingNumber, ModemCallStateEnum.Missed, false));
                        await _logger.LogEvent(ModemLogTypeEnum.Information,
                            $"Missed call from {_currentIncomingNumber}");

                        // Reset call state
                        _currentIncomingNumber = null;
                        _ringStartTime = null;
                    }

                    // Check if outgoing call was unsuccessful
                    if (!foundDialingCall && !foundActiveCall && _currentOutgoingNumber != null && !_callAnswered)
                    {
                        // Call is no longer dialing and wasn't answered - it failed or was canceled
                        await _logger.LogEvent(ModemLogTypeEnum.Information,
                            $"Call to {_currentOutgoingNumber} was unsuccessful");

                        await ResetCallState();
                    }
                }

                // Check for ring/dialing timeout
                if (_ringStartTime.HasValue)
                {
                    TimeSpan ringDuration = DateTime.Now - _ringStartTime.Value;

                    // Check for incoming call timeout
                    if (_currentIncomingNumber != null && !_callAnswered && ringDuration.TotalSeconds > 60)
                    {
                        // Incoming call timed out
                        OnCallMissed?.Invoke(this, new CallEventArgs(_currentIncomingNumber, ModemCallStateEnum.Missed, false));
                        await _logger.LogEvent(ModemLogTypeEnum.Information,
                            $"Call from {_currentIncomingNumber} timed out");

                        // Reset call state
                        _currentIncomingNumber = null;
                        _ringStartTime = null;
                    }

                    // Check for outgoing call timeout
                    if (_currentOutgoingNumber != null && !_callAnswered && ringDuration.TotalSeconds > 90)
                    {
                        // Outgoing call timed out
                        await _logger.LogEvent(ModemLogTypeEnum.Information,
                            $"Call to {_currentOutgoingNumber} timed out after 90 seconds");

                        // Try to explicitly hang up the call
                        await _commandProcessor.SendCommand("ATH");

                        await ResetCallState();
                    }
                }

                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error monitoring call status: {ex.Message}");
                await Task.Delay(1000, _cts.Token);
                return true;
            }
            finally
            {
                _callMonitorProcessing = false;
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
                OnIncomingCall?.Invoke(this, new CallEventArgs(phoneNumber, ModemCallStateEnum.Ringing, false));
                await _logger.LogEvent(ModemLogTypeEnum.Information, $"Incoming call from {phoneNumber}");
            }
        }

        private async Task ResetCallState(bool sendEndCallEvent = true)
        {
            if (_stateManager.IsInCall)
            {
                string? phoneNumber = _currentOutgoingNumber != null ? _currentOutgoingNumber : _currentIncomingNumber;
                if (sendEndCallEvent)
                {
                    OnCallEnded?.Invoke(this, new CallEventArgs(phoneNumber, ModemCallStateEnum.Ended, _currentOutgoingNumber != null));
                }  

                _stateManager.SetInCallState(false);
            }

            _currentIncomingNumber = null;
            _currentOutgoingNumber = null;
            _ringStartTime = null;
            _callAnswered = false;
        }

        public async Task<bool> MakeCall(string phoneNumber)
        {
            if (this.IsDialingCall)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Warning, $"Cannot make call to {phoneNumber}: Already dialing");
                return false;
            }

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
                var (success, response) = (await _commandProcessor.SendCommand($"ATD{phoneNumber};"));
                if (success)
                {
                    _callMonitorPaused = true;
                    while (_callMonitorProcessing)
                    {
                        await Task.Delay(100, _cts.Token);
                    }

                    await ResetCallState();
                    _currentOutgoingNumber = phoneNumber;
                    _ringStartTime = DateTime.Now;

                    await _logger.LogEvent(ModemLogTypeEnum.Information, $"Call initiated to {phoneNumber}");

                    _callMonitorPaused = false;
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
                var (success, response) = (await _commandProcessor.SendCommand("ATA", isMultiLine: true));
                if (success)
                {
                    _callAnswered = true;
                    _stateManager.SetInCallState(true);

                    OnCallAnswered?.Invoke(this, new CallEventArgs(_currentIncomingNumber, ModemCallStateEnum.Active, false));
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

        public async Task<bool> EndActiveCall()
        {
            try
            {
                _callMonitorPaused = true;
                while (_callMonitorProcessing)
                {
                    await Task.Delay(100, _cts.Token);
                }

                var enableEndCall = (await _commandProcessor.SendCommand("AT+CVHU=0")).success;
                if (!enableEndCall)
                {
                    await _logger.LogEvent(ModemLogTypeEnum.Error, "Error enabling end call because CVHU command failed");
                    return false;
                }
                var success = (await _commandProcessor.SendCommand("ATH")).success;
                if (success)
                {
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
            finally
            {
                _callMonitorPaused = false;
            }
        }

        public async Task<bool> EndRingingCalls()
        {
            try
            {
                _callMonitorPaused = true;
                while (_callMonitorProcessing)
                {
                    await Task.Delay(100, _cts.Token);
                }

                var success = (await _commandProcessor.SendCommand("AT+CHUP")).success;
                if (success)
                {
                    await ResetCallState();
                    await _logger.LogEvent(ModemLogTypeEnum.Information, "Ringing calls ended");
                }
                return success;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error ending call: {ex.Message}");
                return false;
            }
            finally
            {
                _callMonitorPaused = false;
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
                catch (OperationCanceledException) { }

                try
                {
                    _cts.Dispose();
                }
                catch (ObjectDisposedException) { /* ignore */ }
            }
        }
    }
}
