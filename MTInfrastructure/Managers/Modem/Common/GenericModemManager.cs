using Microsoft.Extensions.Logging;
using MTCore.Entities.Enums;
using MTCore.Entities.Helpers;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Events;
using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem.Manager;
using MTCore.Interfaces.Modem;
using MTInfrastructure.Helpers;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Managers.Modem.Common
{
    public abstract class GenericModemManager : IModemManager
    {
        protected readonly ILogger _systemLogger;
        protected IModemLogger? _modemLogger;
        protected readonly ICommandProcessor _commandProcessor;
        protected readonly ModemSettings _settings;
        private readonly CancellationTokenSource _instanceCts;
        private bool _disposed;

        // State Tracking
        private string _imei = string.Empty;
        private ModemStateEnum _currentState = ModemStateEnum.Initializing;
        private ModemSimStateEnum _simState = ModemSimStateEnum.Unknown;
        private string _networkOperator = string.Empty;
        private int _signalStrength = 0; // 0-100
        private bool _isInCall = false;
        private bool _isInitialized = false;
        private bool _isRadioEnabled = true; // Assume enabled until proven otherwise

        // Call State Tracking
        private Task? _callMonitorTask;
        private bool _callMonitorProcessing;
        private bool _callMonitorPaused;
        private string? _currentIncomingNumber;
        private string? _currentOutgoingNumber;
        private DateTime? _ringStartTime;
        private bool _callAnswered;

        // USSD State Tracking
        private bool _isUssdSessionActive;

        // Abstract Properties/Methods (Must be implemented by derived classes)
        public abstract ModemTypeEnum ModemType { get; }
        protected abstract Task<bool> InitializeAudioHardwareAsync();
        protected abstract Task<bool> ConfigureAudioParametersAsync();
        protected abstract Task<bool> StartModemAudioStreamAsync();
        protected abstract Task<bool> StopModemAudioStreamAsync();
        protected abstract Task<FunctionReturnResult> SendModemAudioDataAsync(byte[] data);
        public abstract bool IsAudioEnabled { get; }
        public abstract int AudioSampleRate { get; }
        public abstract int AudioBitsPerSample { get; }
        public abstract int AudioChannels { get; }


        // Properties (Implemented)
        public string IMEI => _imei;
        public ModemStateEnum State => _currentState;
        public ModemSimStateEnum SimState => _simState;
        public string NetworkOperator => _networkOperator;
        public int SignalStrength => _signalStrength;
        public bool IsInCall => _isInCall;
        public bool IsInitialized => _isInitialized;
        public bool IsUssdSessionActive => _isUssdSessionActive;


        // Events
        public event EventHandler<CallEventArgs>? OnIncomingCall;
        public event EventHandler<CallEventArgs>? OnCallAnswered;
        public event EventHandler<CallEventArgs>? OnCallEnded;
        public event EventHandler<CallEventArgs>? OnCallMissed;
        public event EventHandler<MessageEventArgs>? OnIncomingMessage;
        public event EventHandler<ModemStateEventArgs>? OnStateChanged;
        public event EventHandler<NetworkEventArgs>? OnNetworkStateChanged;
        public event EventHandler<AudioDataEventArgs>? OnAudioDataReceived; // To be forwarded by derived class
        public event EventHandler<DtmfEventArgs>? OnDtmfReceived;
        public event EventHandler<UssdEventArgs>? OnUssdResponse;


        protected GenericModemManager(
            ICommandProcessor commandProcessor,
            IModemLogger? modemLogger,
            ModemSettings settings,
            ILogger systemLogger)
        {
            _commandProcessor = commandProcessor;
            _modemLogger = modemLogger;
            _settings = settings;
            _systemLogger = systemLogger;
            _instanceCts = new CancellationTokenSource();

            RegisterCommandProcessorEvents();
        }

        private void RegisterCommandProcessorEvents()
        {
            _commandProcessor.OnIncomingMessage += HandleIncomingMessageFromProcessor;
            _commandProcessor.OnDtmfReceived += HandleDtmfFromProcessor;
            _commandProcessor.OnUssdResponse += HandleUssdFromProcessor;
            _commandProcessor.OnVoiceCallBeginRecieved += HandleVoiceCallBeginFromProcessor;
            _commandProcessor.OnVoiceCallEndRecieved += HandleVoiceCallEndFromProcessor;
        }

        private void UnregisterCommandProcessorEvents()
        {
            _commandProcessor.OnIncomingMessage -= HandleIncomingMessageFromProcessor;
            _commandProcessor.OnDtmfReceived -= HandleDtmfFromProcessor;
            _commandProcessor.OnUssdResponse -= HandleUssdFromProcessor;
            _commandProcessor.OnVoiceCallBeginRecieved -= HandleVoiceCallBeginFromProcessor;
            _commandProcessor.OnVoiceCallEndRecieved -= HandleVoiceCallEndFromProcessor;
        }


        // Core Methods
        public virtual async Task<bool> InitializeAsync()
        {
            if (_isInitialized) return true;

            UpdateStateInternal(ModemStateEnum.Initializing);
            if (!await _commandProcessor.OpenPortAsync())
            {
                UpdateStateInternal(ModemStateEnum.Error);
                return false;
            }
            _commandProcessor.Start();

            // Basic AT communication test
            var (atOk, _) = await _commandProcessor.SendCommandAsync("AT", disableLogging: true);
            if (!atOk)
            {
                UpdateStateInternal(ModemStateEnum.Error);
                return false;
            }

            // Enable echo for reliable parsing (usually default but good practice)
            await _commandProcessor.SendCommandAsync("ATE1", disableLogging: true);

            // Hang up any residual calls
            await _commandProcessor.SendCommandAsync("ATH", disableLogging: true);

            // Get IMEI
            if (!await UpdateModemInformationAsync(true))
            {
                UpdateStateInternal(ModemStateEnum.Error);
                return false;
            }

            // Initialize and configure audio hardware (specific to derived class)
            if (!await InitializeAudioHardwareAsync())
            {
                UpdateStateInternal(ModemStateEnum.Error);
                return false;
            }
            if (!await ConfigureAudioParametersAsync())
            {
                UpdateStateInternal(ModemStateEnum.Error);
                return false;
            }

            // SMS Configuration
            var smsInitTransaction = _commandProcessor.CreateTransaction("SmsInitialization");
            smsInitTransaction.AddCommand(_commandProcessor.CreateCommand("AT+CMGF=1", disableLogging: true)); // Set SMS to Text Mode
            smsInitTransaction.AddCommand(_commandProcessor.CreateCommand("AT+CNMI=1,2,0,0,0", disableLogging: true)); // Route SMS URCs (+CMT) directly to TE
            var (smsInitOk, _) = await _commandProcessor.ExecuteTransactionAsync(smsInitTransaction);
            if (!smsInitOk)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Failed basic SMS configuration (AT+CMGF=1 / AT+CNMI=1,2...).");
            }

            // Call Configuration
            var callInitTransaction = _commandProcessor.CreateTransaction("CallInitialization");
            callInitTransaction.AddCommand(_commandProcessor.CreateCommand("AT+CLIP=1", disableLogging: true)); // Enable Calling Line Identification Presentation
            callInitTransaction.AddCommand(_commandProcessor.CreateCommand("AT+COLP=1", disableLogging: true)); // Enable Connected Line Identification Presentation
            var (callInitOk, _) = await _commandProcessor.ExecuteTransactionAsync(callInitTransaction);
            if (!callInitOk)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Failed basic call configuration (AT+CLIP=1 / AT+COLP=1).");
            }

            // Start monitoring tasks
            StartStatusMonitoring();
            StartCallMonitoring();

            _isInitialized = true;
            await LogEvent(ModemLogTypeEnum.Information, "Modem initialized successfully.");
            UpdateStateInternal(ModemStateEnum.Ready); // Consider SIM state?
            return true;
        }

        public Task LogEvent(ModemLogTypeEnum type, string message, ModemATCommandData? relatedCommand = null, bool isUserGenerated = false)
        {
            if (_modemLogger == null) return Task.CompletedTask;
            if (relatedCommand != null && relatedCommand.DisableLogging) return Task.CompletedTask;

            return _modemLogger.LogEvent(type, message, relatedCommand, isUserGenerated);
        }

        public virtual async Task<bool> UpdateModemInformationAsync(bool disableLogging = true)
        {
            try
            {
                // Try method 1: ATI command (less reliable for just IMEI)
                var (success, response) = await _commandProcessor.SendCommandAsync("ATI", timeout: 5000, isMultiLine: true, disableLogging: disableLogging);
                if (success && response.Count > 0)
                {
                    foreach (var line in response)
                    {
                        if (line.StartsWith("IMEI:"))
                        {
                            _imei = line.Replace("IMEI:", "").Trim();
                            if (!string.IsNullOrEmpty(_imei)) return true;
                        }
                    }
                }

                // Try method 2: AT+GSN command (often better for just IMEI)
                var gsnResult = await _commandProcessor.SendCommandAsync("AT+GSN", timeout: 5000, isMultiLine: true, disableLogging: disableLogging);
                if (gsnResult.success && gsnResult.response.Count > 0)
                {
                    foreach (var line in gsnResult.response)
                    {
                        // IMEI is typically 15 digits, check if line could be it
                        if (line.Length >= 14 && line.Length <= 16 && line.All(char.IsDigit))
                        {
                            _imei = line.Trim();
                            if (!string.IsNullOrEmpty(_imei)) return true;
                        }
                    }
                }

                // Try method 3: AT+CGSN command (alternative standard)
                var cgsnResult = await _commandProcessor.SendCommandAsync("AT+CGSN", timeout: 5000, isMultiLine: true, disableLogging: disableLogging);
                if (cgsnResult.success && cgsnResult.response.Count > 0)
                {
                    foreach (var line in cgsnResult.response)
                    {
                        if (line.Length >= 14 && line.Length <= 16 && line.All(char.IsDigit))
                        {
                            _imei = line.Trim();
                            if (!string.IsNullOrEmpty(_imei)) return true;
                        }
                    }
                }


                await LogEvent(ModemLogTypeEnum.Error, "Failed to get IMEI from modem after multiple attempts.");
                return false;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception retrieving modem information: {ex.Message}");
                return false;
            }
        }

        public virtual void SetModemLogger(IModemLogger modemLogger)
        {
            _modemLogger = modemLogger;
            _commandProcessor.SetModemLogger(modemLogger);
        }

        // State Management Implementation
        private void StartStatusMonitoring()
        {
            Task.Run(async () =>
            {
                while (!_instanceCts.Token.IsCancellationRequested)
                {
                    try
                    {
                        if (_currentState == ModemStateEnum.Ready && _isRadioEnabled)
                        {
                            await UpdateSimStatusAsync();
                            await UpdateSignalStrengthAsync();
                            await UpdateNetworkOperatorAsync();
                        }
                        await Task.Delay(_settings.MonitoringIntervalMs, _instanceCts.Token);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        await LogEvent(ModemLogTypeEnum.Error, $"Error in status monitoring loop: {ex.Message}");
                        await Task.Delay(5000, _instanceCts.Token); // Longer delay on error
                    }
                }
            }, _instanceCts.Token).FireAndForget(_systemLogger);
        }

        private static readonly ModemATCommandData SimStatusATCommand = new ModemATCommandData("AT+CPIN?", ICommandProcessor.DefaultSuccessResponses, ICommandProcessor.DefaultFailureResponses, 5000, true, true);
        protected async Task UpdateSimStatusAsync()
        {
            if (!IsInitialized) return;
            try
            {
                var (success, response) = await _commandProcessor.SendCommandAsync(SimStatusATCommand);
                if (success && response.Count > 0)
                {
                    var newStatus = ParseSimStatus(response[0]);
                    if (newStatus != _simState)
                    {
                        _simState = newStatus;
                        await LogEvent(ModemLogTypeEnum.Information, $"SIM Status: {Enum.GetName(_simState)}");
                        // Optionally update overall state if SIM becomes Ready/Error
                        if (_simState == ModemSimStateEnum.Ready && _currentState != ModemStateEnum.Ready) UpdateStateInternal(ModemStateEnum.Ready);
                        else if (_simState == ModemSimStateEnum.Error && _currentState != ModemStateEnum.Error) UpdateStateInternal(ModemStateEnum.Error);
                    }
                }
                else if (!success)
                {
                    await LogEvent(ModemLogTypeEnum.Warning, "Failed to query SIM status (AT+CPIN?).");
                    if (_simState != ModemSimStateEnum.Error) _simState = ModemSimStateEnum.Unknown; // Revert to unknown on failure
                }
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception updating SIM status: {ex.Message}");
                if (_simState != ModemSimStateEnum.Error) _simState = ModemSimStateEnum.Error;
            }
        }
        private ModemSimStateEnum ParseSimStatus(string response)
        {
            if (response.Contains("+CPIN: READY")) return ModemSimStateEnum.Ready;
            if (response.Contains("SIM PIN")) return ModemSimStateEnum.PinRequired;
            if (response.Contains("SIM PUK")) return ModemSimStateEnum.PukRequired;
            if (response.Contains("NOT INSERTED") || response.Contains("REMOVED")) return ModemSimStateEnum.NotInserted; // Variations
            if (response.Contains("NOT READY")) return ModemSimStateEnum.Initializing; // Or could be error
            return ModemSimStateEnum.Unknown; // Or Error if response indicates failure explicitly
        }

        private static readonly ModemATCommandData SignalStrengthATCommand = new ModemATCommandData("AT+CSQ", ICommandProcessor.DefaultSuccessResponses, ICommandProcessor.DefaultFailureResponses, 1000, true, true);
        protected async Task UpdateSignalStrengthAsync()
        {
            if (SimState != ModemSimStateEnum.Ready)
            {
                if (_signalStrength != 0)
                {
                    _signalStrength = 0;
                    OnNetworkStateChanged?.Invoke(this, new NetworkEventArgs(NetworkOperator, _signalStrength));
                }
                return;
            }

            try
            {
                var (success, response) = await _commandProcessor.SendCommandAsync(SignalStrengthATCommand);
                if (success && response.Count > 0 && response[0].Contains("+CSQ:"))
                {
                    var match = Regex.Match(response[0], @"\+CSQ: (\d+),");
                    if (match.Success)
                    {
                        var rssi = int.Parse(match.Groups[1].Value);
                        var newSignalStrength = CalculateSignalStrengthPercent(rssi);
                        if (newSignalStrength != _signalStrength)
                        {
                            _signalStrength = newSignalStrength;
                            OnNetworkStateChanged?.Invoke(this, new NetworkEventArgs(NetworkOperator, _signalStrength));
                        }
                    }
                }
                else if (!success)
                {
                    await LogEvent(ModemLogTypeEnum.Warning, "Failed to query signal strength (AT+CSQ).");
                    if (_signalStrength != 0) _signalStrength = 0; // Revert to 0 on failure
                }
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception updating signal strength: {ex.Message}");
                if (_signalStrength != 0) _signalStrength = 0;
            }
        }
        private int CalculateSignalStrengthPercent(int rssi)
        {
            // AT+CSQ <rssi>,<ber>
            // rssi: 0=-113dBm, 1=-111dBm, ..., 30=-53dBm, 31=-51dBm, 99=Not known/detectable
            if (rssi == 99 || rssi < 0) return 0;
            if (rssi > 31) return 100; // Should not happen per spec, but cap it
            // Simple linear mapping (0-31 -> 0-100)
            return (int)Math.Round(rssi * 100.0 / 31.0);
        }

        private static readonly ModemATCommandData NetworkOperatorATCommand = new ModemATCommandData("AT+COPS?", ICommandProcessor.DefaultSuccessResponses, ICommandProcessor.DefaultFailureResponses, 5000, true, true);
        protected async Task UpdateNetworkOperatorAsync()
        {
            if (SimState != ModemSimStateEnum.Ready)
            {
                if (!string.IsNullOrEmpty(_networkOperator))
                {
                    _networkOperator = string.Empty;
                    OnNetworkStateChanged?.Invoke(this, new NetworkEventArgs(_networkOperator, SignalStrength));
                }
                return;
            }
            try
            {
                var (success, response) = await _commandProcessor.SendCommandAsync(NetworkOperatorATCommand);
                if (success && response.Count > 0 && response[0].Contains("+COPS:"))
                {
                    // +COPS: <mode>,[<format>,<oper>[,<AcT>]]
                    var match = Regex.Match(response[0], @"\+COPS: \d,\d,""(.+?)"""); // Non-greedy match for operator name
                    if (match.Success)
                    {
                        var newOperator = match.Groups[1].Value;
                        if (newOperator != _networkOperator)
                        {
                            _networkOperator = newOperator;
                            OnNetworkStateChanged?.Invoke(this, new NetworkEventArgs(_networkOperator, SignalStrength));
                            await LogEvent(ModemLogTypeEnum.Information, $"Network operator: {_networkOperator}");
                        }
                    }
                    else
                    {
                        // Could be registered but operator name not available
                        if (!string.IsNullOrEmpty(_networkOperator))
                        {
                            _networkOperator = string.Empty;
                            OnNetworkStateChanged?.Invoke(this, new NetworkEventArgs(_networkOperator, SignalStrength));
                        }
                    }
                }
                else if (!success)
                {
                    await LogEvent(ModemLogTypeEnum.Warning, "Failed to query network operator (AT+COPS?).");
                    if (!string.IsNullOrEmpty(_networkOperator)) _networkOperator = string.Empty; // Revert on failure
                }
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception updating network operator: {ex.Message}");
                if (!string.IsNullOrEmpty(_networkOperator)) _networkOperator = string.Empty;
            }
        }

        protected void UpdateStateInternal(ModemStateEnum newState)
        {
            if (_currentState != newState)
            {
                _currentState = newState;
                OnStateChanged?.Invoke(this, new ModemStateEventArgs(newState));
                LogEvent(ModemLogTypeEnum.Information, $"Modem state changed to: {newState}").FireAndForget(_systemLogger);
            }
        }

        protected void SetInCallState(bool inCall)
        {
            if (_isInCall != inCall)
            {
                _isInCall = inCall;
                // Potentially update overall state if needed? e.g., ModemStateEnum.InCall
                // Or just rely on IsInCall property.
                LogEvent(ModemLogTypeEnum.Information, $"Call state changed: {(inCall ? "Active" : "Inactive")}").FireAndForget(_systemLogger);
            }
        }

        /**
         * 
         * 
         * Call Management Implementation
         * 
         * 
        **/

        private void StartCallMonitoring()
        {
            _callMonitorTask = Task.Run(MonitorCallStatusAsync, _instanceCts.Token);
            _callMonitorTask.FireAndForget(_systemLogger);
        }

        private async Task MonitorCallStatusAsync()
        {
            while (!_instanceCts.Token.IsCancellationRequested)
            {
                bool shouldDelay = true;
                try
                {
                    if (_callMonitorPaused || _currentState != ModemStateEnum.Ready || !_isRadioEnabled)
                    {
                        await Task.Delay(200, _instanceCts.Token);
                        continue;
                    }

                    _callMonitorProcessing = true;
                    if (!await UpdateCallStatusInternalAsync())
                    {
                        // Error occurred, longer delay
                        await Task.Delay(2000, _instanceCts.Token);
                        shouldDelay = false;
                    }

                    await Task.Delay(50, _instanceCts.Token);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"Error in call monitoring loop: {ex.Message}");
                    await Task.Delay(2000, _instanceCts.Token); // Longer delay on error
                    shouldDelay = false;
                }
                finally
                {
                    _callMonitorProcessing = false;
                }

                if (shouldDelay)
                {
                    // Normal delay between checks
                    await Task.Delay(500, _instanceCts.Token);
                }
            }
            await LogEvent(ModemLogTypeEnum.Information, "Call monitoring task finished.");
        }

        private static readonly ModemATCommandData CallStatusATCommand = new ModemATCommandData("AT+CLCC", ICommandProcessor.DefaultSuccessResponses, ICommandProcessor.DefaultFailureResponses, timeout: 5000, isMultiLine: true, disableLogging: true);
        private async Task<bool> UpdateCallStatusInternalAsync()
        {
            try
            {
                var (success, response) = await _commandProcessor.SendCommandAsync(CallStatusATCommand);
                if (!success)
                {
                    await LogEvent(ModemLogTypeEnum.Warning, "Failed to get call status (AT+CLCC).");
                    return false; // Indicate error
                }

                bool foundActiveCall = false;
                bool foundIncomingCall = false;
                bool foundDialingCall = false;
                string? incomingNumber = null;

                // Parse +CLCC response
                foreach (var line in response)
                {
                    if (line.StartsWith("+CLCC:"))
                    {
                        // +CLCC: <id>,<dir>,<stat>,<mode>,<mpty>[,<number>,<type>[,<alpha>[,<priority>]]]
                        var parts = line.Split(',');
                        if (parts.Length >= 6 &&
                            int.TryParse(parts[1].Trim(), out int dir) && // 0=MO, 1=MT
                            int.TryParse(parts[2].Trim(), out int stat)) // 0=active, 1=held, 2=dialing, 3=alerting, 4=incoming, 5=waiting, 6=disconnect
                        {
                            string? number = parts.Length >= 6 && parts[5].Contains("\"") ? parts[5].Trim('"', ' ') : null;
                            if (string.IsNullOrWhiteSpace(number)) number = null; // Treat empty/whitespace number as null


                            if (dir == 0) // Outgoing (MO)
                            {
                                if (stat == 2 || stat == 3) // Dialing or Alerting
                                {
                                    foundDialingCall = true;
                                    if (_currentOutgoingNumber == null && number != null) // New outgoing call detected
                                    {
                                        _currentOutgoingNumber = number;
                                        await LogEvent(ModemLogTypeEnum.Information, $"Outgoing call detected: {number}");
                                    }
                                }
                                else if (stat == 0 && _currentOutgoingNumber != null && !_callAnswered) // Active, was outgoing, not yet marked answered
                                {
                                    foundActiveCall = true;
                                    _callAnswered = true;
                                    SetInCallState(true);
                                    OnCallAnswered?.Invoke(this, new CallEventArgs(_currentOutgoingNumber, ModemCallStateEnum.Active, true));
                                    await LogEvent(ModemLogTypeEnum.Information, $"Outgoing call to {_currentOutgoingNumber} answered.");
                                }
                                else if (stat == 0) // Already active MO call
                                {
                                    foundActiveCall = true;
                                }
                            }
                            else if (dir == 1) // Incoming (MT)
                            {
                                if (stat == 4 || stat == 5) // Incoming or Waiting
                                {
                                    foundIncomingCall = true;
                                    incomingNumber = number;
                                }
                                else if (stat == 0 && _currentIncomingNumber != null && !_callAnswered) // Active, was incoming, not yet marked answered
                                {
                                    foundActiveCall = true;
                                    _callAnswered = true;
                                    SetInCallState(true);
                                    OnCallAnswered?.Invoke(this, new CallEventArgs(_currentIncomingNumber, ModemCallStateEnum.Active, false));
                                    await LogEvent(ModemLogTypeEnum.Information, $"Incoming call from {_currentIncomingNumber} answered.");
                                }
                                else if (stat == 0) // Already active MT call
                                {
                                    foundActiveCall = true;
                                }
                            }
                            // Ignore stat 6 (disconnect) here, rely on NO CARRIER URC or lack of active calls in next check
                        }
                    }
                }

                // --- State Transition Logic ---

                // Call Connected: If we newly detected an active call
                if (foundActiveCall && !_isInCall)
                {
                    SetInCallState(true);
                    // (Answered events are handled above based on MO/MT)
                }

                // Call Ended: If no calls found but we thought we were in one
                if (!foundActiveCall && !foundDialingCall && !foundIncomingCall && _isInCall)
                {
                    await ResetCallStateAsync(true); // Reset state and fire OnCallEnded
                }

                // New Incoming Call: If incoming found and we didn't know about it
                if (foundIncomingCall && incomingNumber != null && _currentIncomingNumber == null)
                {
                    _currentIncomingNumber = incomingNumber;
                    _ringStartTime = DateTime.UtcNow;
                    _callAnswered = false;
                    OnIncomingCall?.Invoke(this, new CallEventArgs(incomingNumber, ModemCallStateEnum.Ringing, false));
                    await LogEvent(ModemLogTypeEnum.Information, $"Incoming call detected from {incomingNumber}");
                }

                // Missed Call: If we knew about an incoming call, but it's gone now and wasn't answered
                if (!foundIncomingCall && _currentIncomingNumber != null && !_callAnswered)
                {
                    string missedNumber = _currentIncomingNumber;
                    await ResetCallStateAsync(false); // Reset state without firing OnCallEnded
                    OnCallMissed?.Invoke(this, new CallEventArgs(missedNumber, ModemCallStateEnum.Missed, false));
                    await LogEvent(ModemLogTypeEnum.Information, $"Missed call from {missedNumber}");
                }

                // Unsuccessful Outgoing Call: If we knew about outgoing, but it's gone and wasn't answered/active
                if (!foundDialingCall && !foundActiveCall && _currentOutgoingNumber != null && !_callAnswered)
                {
                    string failedNumber = _currentOutgoingNumber;
                    await ResetCallStateAsync(true); // Treat as ended/failed
                    await LogEvent(ModemLogTypeEnum.Information, $"Outgoing call to {failedNumber} failed or was not answered.");
                }

                // Ringing Timeout Check
                if (_ringStartTime.HasValue && !_callAnswered)
                {
                    TimeSpan ringDuration = DateTime.UtcNow - _ringStartTime.Value;
                    if (_currentIncomingNumber != null && ringDuration.TotalSeconds > _settings.IncomingCallTimeoutSec)
                    {
                        await LogEvent(ModemLogTypeEnum.Warning, $"Incoming call from {_currentIncomingNumber} timed out after {_settings.IncomingCallTimeoutSec}s.");
                        await EndRingingCallsAsync(); // Attempt to hang up ringing call
                        // Missed call event will likely be triggered on next CLCC check
                    }
                    else if (_currentOutgoingNumber != null && ringDuration.TotalSeconds > _settings.OutgoingCallTimeoutSec)
                    {
                        await LogEvent(ModemLogTypeEnum.Warning, $"Outgoing call to {_currentOutgoingNumber} timed out after {_settings.OutgoingCallTimeoutSec}s.");
                        await EndActiveCallAsync(); // Attempt to hang up dialing call
                                                    // Failed call event will likely be triggered on next CLCC check
                    }
                }

                return true; // Indicate success
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception in UpdateCallStatusInternalAsync: {ex.Message}");
                return false; // Indicate error
            }
        }


        private async Task ResetCallStateAsync(bool fireEndEvent)
        {
            string? endedNumber = _currentIncomingNumber ?? _currentOutgoingNumber;
            bool wasOutgoing = _currentOutgoingNumber != null;

            if (fireEndEvent && endedNumber != null && _isInCall) // Only fire end if we were actually in a call state
            {
                OnCallEnded?.Invoke(this, new CallEventArgs(endedNumber, ModemCallStateEnum.Ended, wasOutgoing));
                await LogEvent(ModemLogTypeEnum.Information, $"Call ended with {endedNumber}.");
            }

            _currentIncomingNumber = null;
            _currentOutgoingNumber = null;
            _ringStartTime = null;
            _callAnswered = false;
            if (_isInCall)
            {
                SetInCallState(false); // Update internal state after firing event
            }
        }


        public virtual async Task<bool> MakeCallAsync(string phoneNumber)
        {
            if (string.IsNullOrWhiteSpace(phoneNumber))
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot make call: Phone number is empty.");
                return false;
            }
            if (_isInCall || _currentOutgoingNumber != null || _currentIncomingNumber != null)
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"Cannot make call to {phoneNumber}: Already in a call state.");
                return false;
            }
            if (_currentState != ModemStateEnum.Ready || SimState != ModemSimStateEnum.Ready)
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"Cannot make call to {phoneNumber}: Modem not ready or SIM not ready.");
                return false;
            }

            try
            {
                // Use pause mechanism for monitor task
                _callMonitorPaused = true;
                while (_callMonitorProcessing) await Task.Delay(50, _instanceCts.Token); // Wait if monitor is mid-check


                // ATD<number>; (semicolon for voice call)
                var (success, _) = await _commandProcessor.SendCommandAsync($"ATD{phoneNumber};");
                if (success)
                {
                    await ResetCallStateAsync(false); // Clear any previous stale state
                    _currentOutgoingNumber = phoneNumber; // Set dialing state *after* command sent
                    _ringStartTime = DateTime.UtcNow;
                    _callAnswered = false; // Explicitly reset
                    await LogEvent(ModemLogTypeEnum.Information, $"Call initiated to {phoneNumber}");
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"Failed to initiate call command (ATD{phoneNumber};).");
                    // Reset state if command fails immediately
                    await ResetCallStateAsync(false);
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception making call to {phoneNumber}: {ex.Message}");
                await ResetCallStateAsync(false);
                return false;
            }
            finally
            {
                _callMonitorPaused = false; // Resume monitoring
            }
        }

        public virtual async Task<bool> AnswerCallAsync()
        {
            if (_currentIncomingNumber == null || _callAnswered)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot answer call: No incoming call or already answered.");
                return false;
            }

            try
            {
                var (success, _) = await _commandProcessor.SendCommandAsync("ATA");
                if (success)
                {
                    // State updated by CLCC monitor, but log immediately
                    await LogEvent(ModemLogTypeEnum.Information, $"Answering call from {_currentIncomingNumber}.");
                    // _callAnswered and _isInCall flags will be set by the monitor task shortly
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Failed to send answer command (ATA).");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception answering call: {ex.Message}");
                return false;
            }
        }

        public virtual async Task<bool> EndActiveCallAsync()
        {
            if (!_isInCall && _currentOutgoingNumber == null) // Check both in case dialing timed out but state not reset
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot end call: Not currently in an active or dialing call.");
                return false;
            }

            try
            {
                _callMonitorPaused = true;
                while (_callMonitorProcessing) await Task.Delay(50, _instanceCts.Token);

                // Standard hangup command ATH
                // Some guides suggest AT+CVHU=0 first, but ATH is more universal. Add CVHU if needed.
                var (success, _) = await _commandProcessor.SendCommandAsync("ATH");
                if (success)
                {
                    await LogEvent(ModemLogTypeEnum.Information, "Hangup command (ATH) sent successfully.");
                    // Call state will be fully reset by the monitor task or NO CARRIER URC.
                    // Force reset here for faster UI feedback if needed, but might conflict with monitor
                    // await ResetCallStateAsync(true); // Consider if immediate reset is desired vs letting monitor handle it
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Failed to send hangup command (ATH).");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception ending call: {ex.Message}");
                return false;
            }
            finally
            {
                _callMonitorPaused = false;
            }
        }

        public virtual async Task<bool> EndRingingCallsAsync()
        {
            if (_currentIncomingNumber == null || _callAnswered)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot end ringing call: No incoming call or it was answered.");
                return false;
            }
            try
            {
                _callMonitorPaused = true;
                while (_callMonitorProcessing) await Task.Delay(50, _instanceCts.Token);

                // AT+CHUP is often used to hang up an MT call *before* answering
                var (success, _) = await _commandProcessor.SendCommandAsync("AT+CHUP");
                if (success)
                {
                    await LogEvent(ModemLogTypeEnum.Information, "Hangup ringing command (AT+CHUP) sent successfully.");
                    // State reset handled by monitor or NO CARRIER
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Failed to send hangup ringing command (AT+CHUP). Trying ATH...");
                    // Fallback to ATH if CHUP fails or isn't supported
                    var (athSuccess, _) = await _commandProcessor.SendCommandAsync("ATH");
                    if (athSuccess)
                    {
                        await LogEvent(ModemLogTypeEnum.Information, "Fallback hangup command (ATH) sent successfully.");
                    }
                    else
                    {
                        await LogEvent(ModemLogTypeEnum.Error, "Fallback hangup command (ATH) also failed.");
                    }
                    success = athSuccess; // Result is based on fallback if needed
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception ending ringing call: {ex.Message}");
                return false;
            }
            finally
            {
                _callMonitorPaused = false;
            }
        }


        // --- SMS Management Implementation ---
        public virtual async Task<bool> SendMessageAsync(string phoneNumber, string message)
        {
            if (string.IsNullOrWhiteSpace(phoneNumber) || string.IsNullOrWhiteSpace(message))
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot send SMS: Phone number or message is empty.");
                return false;
            }
            if (_currentState != ModemStateEnum.Ready || SimState != ModemSimStateEnum.Ready)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot send SMS: Modem or SIM not ready.");
                return false;
            }

            // Ensure message length is reasonable (check modem limits if needed)
            // PDU mode might be better for non-ASCII, but text mode is simpler for now.

            try
            {
                // 1. Ensure Text Mode (redundant if done in init, but safe)
                var (modeOk, _) = await _commandProcessor.SendCommandAsync("AT+CMGF=1");
                if (!modeOk)
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Failed to set SMS text mode (AT+CMGF=1).");
                    return false;
                }

                // 2. Initiate Send Command
                // Expect "> " prompt
                List<string> successPrompt = new List<string>() { "> " }; // Response we wait for
                var (promptOk, _) = await _commandProcessor.SendCommandAsync($"AT+CMGS=\"{phoneNumber}\"", successResponses: successPrompt, timeout: 5000);

                if (!promptOk)
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"Failed to get SMS prompt (AT+CMGS=\"{phoneNumber}\").");
                    return false;
                }

                // 3. Write Message Body + Ctrl+Z Terminator
                // WriteBytes is synchronous in the underlying library, but we do it after async SendCommand
                if (!_commandProcessor.WriteToSerialPort(message + "\x1A")) // Ctrl+Z = \x1A
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Failed to write SMS message body to serial port.");
                    // We might need to send AT ESC sequence to cancel CMGS? Unlikely to recover easily.
                    return false;
                }

                // 4. Wait for Final OK/ERROR
                // The command processor's *next* read should pick up the final response after Ctrl+Z is processed.
                // However, SendCommandAsync already returned on ">". We need a way to wait for the *actual* send confirmation.
                // This is tricky with the current CommandProcessor design.
                // Workaround: Assume success if write worked, rely on error logs if modem reports ERROR later.
                // Ideal Fix: CommandProcessor handles prompt interaction better.

                await LogEvent(ModemLogTypeEnum.Information, $"SMS message content sent to {phoneNumber}. Waiting for modem confirmation (may not be captured).");
                return true; // Optimistic success
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception sending SMS to {phoneNumber}: {ex.Message}");
                return false;
            }
        }

        public virtual async Task<List<ModemSmsData>> ReadMessagesAsync(bool unreadOnly = false)
        {
            var messages = new List<ModemSmsData>();
            if (_currentState != ModemStateEnum.Ready || SimState != ModemSimStateEnum.Ready)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot read SMS: Modem or SIM not ready.");
                return messages;
            }

            try
            {
                var (modeOk, _) = await _commandProcessor.SendCommandAsync("AT+CMGF=1");
                if (!modeOk)
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Failed to set SMS text mode (AT+CMGF=1).");
                    return messages;
                }

                string listCommand = unreadOnly ? "AT+CMGL=\"REC UNREAD\"" : "AT+CMGL=\"ALL\"";
                var (success, response) = await _commandProcessor.SendCommandAsync(listCommand, timeout: 15000, isMultiLine: true); // Increased timeout for potentially many messages

                if (success)
                {
                    messages.AddRange(ParseCmglResponse(response));
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Warning, $"Failed to list SMS messages ({listCommand}). Response: {string.Join("|", response)}");
                }
                return messages;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception reading SMS messages: {ex.Message}");
                return messages;
            }
        }

        private List<ModemSmsData> ParseCmglResponse(List<string> responseLines)
        {
            var messages = new List<ModemSmsData>();
            ModemSmsData? currentMessage = null;

            foreach (var line in responseLines)
            {
                if (line.StartsWith("+CMGL:"))
                {
                    // If we were processing a message, add it before starting new one (shouldn't happen if body follows header)
                    if (currentMessage?.Message != null) { /* Log potential format error? */ }

                    currentMessage = ParseCmglHeader(line);
                }
                else if (currentMessage != null && currentMessage.Message == null) // Header parsed, next line is body
                {
                    // Only assign body if it's not the "OK" trailer
                    if (!line.Equals("OK", StringComparison.OrdinalIgnoreCase))
                    {
                        currentMessage.Message = line;
                        messages.Add(currentMessage); // Add message *after* body is read
                        currentMessage = null; // Reset for next header
                    }
                }
                // Ignore "OK" and empty lines
            }
            return messages;
        }

        private ModemSmsData? ParseCmglHeader(string headerLine)
        {
            //+CMGL: <index>,<stat>,<oa/da>,[<alpha>],<scts>[,<tooa/toda>,<length>,<message>]
            // Simpler parsing for common fields:
            try
            {
                var parts = headerLine.Split(',');
                if (parts.Length >= 5)
                {
                    var index = int.Parse(parts[0].Replace("+CMGL:", "").Trim());
                    var status = parts[1].Trim('"'); // "REC READ", "REC UNREAD", "STO SENT", "STO UNSENT"
                    var phoneNumber = parts[2].Trim('"');
                    // parts[3] is alpha tag (optional)
                    var timestamp = ParseSmsTimestamp(parts[4].Trim('"')); // Combine date and time potentially separated by more commas

                    // Need to handle timestamp potentially spanning multiple parts if timezone offset is present
                    // Example: "24/03/15,10:30:00+20"
                    int timePartIndex = 4;
                    string timestampString = parts[timePartIndex].Trim('"');
                    if (parts.Length > timePartIndex + 1 && parts[timePartIndex + 1].Contains(':')) // Check if next part looks like time
                    {
                        timestampString += "," + parts[timePartIndex + 1].Trim('"');
                    }

                    return new ModemSmsData
                    {
                        Index = index,
                        PhoneNumber = phoneNumber,
                        Timestamp = ParseSmsTimestamp(timestampString),
                        IsRead = status.Contains("READ") || status.Contains("SENT") // Consider SENT as read?
                                                                                    // Message body comes on the next line
                    };
                }
            }
            catch (Exception ex)
            {
                LogEvent(ModemLogTypeEnum.Error, $"Failed to parse SMS header '{headerLine}': {ex.Message}").FireAndForget(_systemLogger);
            }
            return null;
        }

        private DateTime ParseSmsTimestamp(string timestamp)
        {
            // Format: "yy/MM/dd,HH:mm:ss±zz" (zz is timezone offset in quarters of an hour)
            try
            {
                // Find the end of the time part (before timezone offset)
                int tzIndex = timestamp.IndexOfAny(new char[] { '+', '-' });
                string dateTimePart = tzIndex > 0 ? timestamp.Substring(0, tzIndex) : timestamp;

                return DateTime.ParseExact(
                    dateTimePart,
                    "yy/MM/dd,HH:mm:ss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal); // Assume modem reports local time unless offset is parsed
                                                 // Note: Parsing and using the timezone offset (zz) adds complexity. AssumeLocal is simpler.
            }
            catch
            {
                LogEvent(ModemLogTypeEnum.Warning, $"Could not parse SMS timestamp: '{timestamp}'. Using UtcNow.").FireAndForget(_systemLogger);
                return DateTime.UtcNow; // Fallback
            }
        }

        public virtual async Task<bool> DeleteMessageAsync(int index)
        {
            if (index < 0) return false;
            if (_currentState != ModemStateEnum.Ready)
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"Cannot delete SMS {index}: Modem not ready.");
                return false;
            }
            try
            {
                var (success, _) = await _commandProcessor.SendCommandAsync($"AT+CMGD={index}");
                if (success)
                {
                    await LogEvent(ModemLogTypeEnum.Information, $"Deleted SMS at index {index}");
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Warning, $"Failed to delete SMS at index {index}.");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception deleting SMS at index {index}: {ex.Message}");
                return false;
            }
        }

        public virtual async Task<bool> DeleteAllMessagesAsync()
        {
            if (_currentState != ModemStateEnum.Ready)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot delete all SMS: Modem not ready.");
                return false;
            }
            try
            {
                // AT+CMGD=<index>,<delflag>
                // delflag=4: delete all messages from storage
                var (success, _) = await _commandProcessor.SendCommandAsync("AT+CMGD=1,4"); // Index 1 is arbitrary when using delflag 4
                if (success)
                {
                    await LogEvent(ModemLogTypeEnum.Information, "Deleted all SMS messages command sent.");
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Warning, "Failed to delete all SMS messages (AT+CMGD=1,4).");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception deleting all SMS messages: {ex.Message}");
                return false;
            }
        }


        // --- Audio Management (Abstracted) ---
        public async Task<bool> StartAudioStreamAsync()
        {
            if (!_isInCall)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot start audio stream: Not in call.");
                return false;
            }
            return await StartModemAudioStreamAsync(); // Call derived class implementation
        }

        public async Task<bool> StopAudioStreamAsync()
        {
            // Stop even if not in call, to clean up resources
            return await StopModemAudioStreamAsync(); // Call derived class implementation
        }

        public async Task<FunctionReturnResult> SendAudioDataAsync(byte[] data)
        {
            if (!_isInCall || !IsAudioEnabled) // Check if audio path is enabled by derived class
            {
                return new FunctionReturnResult { Code = "AudioNotActive", Message = "Cannot send audio data: Not in call or audio not enabled." };
            }
            return await SendModemAudioDataAsync(data); // Call derived class implementation
        }

        public virtual async Task<bool> SetAudioVolumeAsync(int volume)
        {
            if (volume < 0 || volume > 100)
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"Invalid volume level: {volume}");
                return false;
            }

            try
            {
                // Convert 0-100 range to modem's volume range (usually 0-5 for CLVL)
                // Some modems might use different commands or ranges (e.g., 0-100 directly)
                // This might need to be adjusted or made abstract/virtual if ranges differ significantly.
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

        protected virtual void RaiseAudioDataReceived(AudioDataEventArgs args)
        {
            OnAudioDataReceived?.Invoke(this, args);
        }

        // --- DTMF Management Implementation ---
        public virtual async Task<bool> SendDtmfAsync(string digits)
        {
            if (string.IsNullOrWhiteSpace(digits)) return false;
            if (!_isInCall)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot send DTMF: Not in call.");
                return false;
            }
            // Basic validation
            if (!digits.All(c => "0123456789*#ABCD".Contains(c)))
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"Invalid DTMF characters: {digits}");
                return false;
            }

            try
            {
                // AT+VTS="<digits>" [,<duration>] (duration optional)
                var (success, _) = await _commandProcessor.SendCommandAsync($"AT+VTS=\"{digits}\"");
                if (success)
                {
                    await LogEvent(ModemLogTypeEnum.Information, $"DTMF tones sent: {digits}");
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Warning, $"Failed to send DTMF tones: {digits}");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception sending DTMF tones {digits}: {ex.Message}");
                return false;
            }
        }

        // --- USSD Management Implementation ---
        public virtual async Task<(bool success, List<string>? response)> SendUssdCodeAsync(string code, string commandSource = "system")
        {
            if (string.IsNullOrWhiteSpace(code)) return (false, null);
            if (_isUssdSessionActive)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot send USSD code: Session already active.");
                return (false, new List<string> { "ERROR: Session active" });
            }
            if (_currentState != ModemStateEnum.Ready || SimState != ModemSimStateEnum.Ready)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot send USSD: Modem or SIM not ready.");
                return (false, new List<string> { "ERROR: Modem/SIM not ready" });
            }

            try
            {
                // AT+CUSD=[<n>[,<str>[,<dcs>]]]
                // n=1: Initiate session
                // str: USSD string
                // dcs=15: Standard GSM 7-bit default alphabet (usually safe)
                // Set GSM character set first? Sometimes needed.
                // await _commandProcessor.SendCommandAsync("AT+CSCS=\"GSM\""); // Optional

                // The response will come via URC (+CUSD:) handled by the processor
                _isUssdSessionActive = true; // Assume active until URC says otherwise
                var (success, cmdResponse) = await _commandProcessor.SendCommandAsync($"AT+CUSD=1,\"{code}\",15", timeout: 30000, isMultiLine: true, commandSource: commandSource);

                if (success)
                {
                    await LogEvent(ModemLogTypeEnum.Information, $"USSD code sent: {code}. Waiting for response URC.");
                    // Response will be handled by OnUssdResponse event
                    return (true, null); // Indicate command sent, response pending via event
                }
                else
                {
                    _isUssdSessionActive = false; // Command failed, session not active
                    await LogEvent(ModemLogTypeEnum.Error, $"Failed to send USSD command (AT+CUSD=1,\"{code}\",15). Response: {string.Join("|", cmdResponse)}");
                    return (false, cmdResponse); // Return command error response
                }
            }
            catch (Exception ex)
            {
                _isUssdSessionActive = false;
                await LogEvent(ModemLogTypeEnum.Error, $"Exception sending USSD code {code}: {ex.Message}");
                return (false, new List<string> { $"ERROR: {ex.Message}" });
            }
        }

        public virtual async Task<bool> CancelUssdSessionAsync()
        {
            if (!_isUssdSessionActive) return true; // Nothing to cancel

            try
            {
                // n=2: Cancel session
                var (success, _) = await _commandProcessor.SendCommandAsync("AT+CUSD=2");
                if (success)
                {
                    _isUssdSessionActive = false;
                    await LogEvent(ModemLogTypeEnum.Information, "USSD session cancelled command sent.");
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Warning, "Failed to send USSD cancel command (AT+CUSD=2).");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception cancelling USSD session: {ex.Message}");
                return false;
            }
        }

        // --- General Control & Diagnostics ---
        public Task<(bool success, List<string> response)> SendCommandAsync(
           string command, uint timeout = 1000, bool isMultiLine = false, bool disableLogging = false, string commandSource = "user")
        {
            return _commandProcessor.SendCommandAsync(command, null, null, timeout, isMultiLine, disableLogging, commandSource);
        }

        public virtual async Task<bool> EnableAsync()
        {
            // Enable full phone functionality
            var (success, _) = await _commandProcessor.SendCommandAsync("AT+CFUN=1", timeout: 10000);
            if (success)
            {
                _isRadioEnabled = true;
                await LogEvent(ModemLogTypeEnum.Information, "Modem radio enabled (AT+CFUN=1).");
                UpdateStateInternal(ModemStateEnum.Ready); // Assume ready after enabling
            }
            else
            {
                await LogEvent(ModemLogTypeEnum.Error, "Failed to enable modem radio (AT+CFUN=1).");
            }
            return success;
        }

        public virtual async Task<bool> DisableAsync()
        {
            // Disable phone functionality (RF off)
            var (success, _) = await _commandProcessor.SendCommandAsync("AT+CFUN=0", timeout: 10000);
            if (success)
            {
                _isRadioEnabled = false;
                SetInCallState(false); // Ensure call state is cleared
                UpdateStateInternal(ModemStateEnum.Disabled);
                await LogEvent(ModemLogTypeEnum.Information, "Modem radio disabled (AT+CFUN=0).");
            }
            else
            {
                await LogEvent(ModemLogTypeEnum.Error, "Failed to disable modem radio (AT+CFUN=0).");
            }
            return success;
        }

        public virtual async Task<bool> RestartAsync()
        {
            await LogEvent(ModemLogTypeEnum.Information, "Attempting modem restart (AT+CFUN=1,1)...");
            UpdateStateInternal(ModemStateEnum.Initializing);
            SetInCallState(false); // Clear call state

            // AT+CFUN=1,1: Full functionality + Reset before setting state
            var (success, _) = await _commandProcessor.SendCommandAsync("AT+CFUN=1,1", timeout: 15000); // Long timeout for reset

            if (success)
            {
                await LogEvent(ModemLogTypeEnum.Information, "Modem restart command sent. Waiting for re-initialization...");
                // Re-initialization will happen naturally as the port reconnects and InitializeAsync is called again by ModemPortsService.
                // Here, we just signal the command was sent. The manager instance might be disposed and recreated.
                _isInitialized = false; // Mark as uninitialized
                return true;
            }
            else
            {
                await LogEvent(ModemLogTypeEnum.Error, "Failed to send modem restart command (AT+CFUN=1,1).");
                UpdateStateInternal(ModemStateEnum.Error); // Indicate error state
                return false;
            }
        }

        // --- Event Handlers for ICommandProcessor ---
        private void HandleIncomingMessageFromProcessor(object? sender, MessageEventArgs e)
        {
            OnIncomingMessage?.Invoke(this, e);
        }
        private void HandleDtmfFromProcessor(object? sender, DtmfEventArgs e)
        {
            OnDtmfReceived?.Invoke(this, e);
        }
        private void HandleUssdFromProcessor(object? sender, UssdEventArgs e)
        {
            // Update local state based on URC
            _isUssdSessionActive = e.IsSessionActive;
            OnUssdResponse?.Invoke(this, e);
        }
        private async void HandleVoiceCallBeginFromProcessor(object? sender, object? e)
        {
            // This might be redundant if CLCC is working well, but can be useful.
            // If we are dialing, this confirms connection start.
            // If incoming, it also confirms start (often happens right after ATA)
            await LogEvent(ModemLogTypeEnum.Information, "Voice call begin URC received.");
            if (!IsInCall)
            {
                SetInCallState(true);
                // Need context (MO/MT) to fire OnCallAnswered accurately here. CLCC is better.
            }
            await StartAudioStreamAsync(); // Ensure audio stream starts on BEGIN URC
        }

        private async void HandleVoiceCallEndFromProcessor(object? sender, object? e)
        {
            await LogEvent(ModemLogTypeEnum.Information, "Voice call end URC received.");
            await StopAudioStreamAsync(); // Ensure audio stream stops on END URC
            if (IsInCall)
            {
                await ResetCallStateAsync(true); // Reset state and fire event if we thought we were in a call
            }
        }

        // --- Dispose Pattern ---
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
                    LogEvent(ModemLogTypeEnum.Information, $"Disposing GenericModemManager ({ModemType})...").FireAndForget(_systemLogger);
                    _instanceCts.Cancel(); // Signal all background tasks to stop

                    UnregisterCommandProcessorEvents();

                    // Wait briefly for monitor tasks
                    try { _callMonitorTask?.Wait(TimeSpan.FromMilliseconds(500)); } catch { }

                    // Stop audio stream explicitly during dispose
                    try { StopAudioStreamAsync().GetAwaiter().GetResult(); } catch { }


                    _commandProcessor.Dispose(); // Dispose injected processor

                    _instanceCts.Dispose();
                }
                _disposed = true;
            }
        }
    }
}