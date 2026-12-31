using Microsoft.Extensions.Logging;
using MTCore.Entities.Enums;
using MTCore.Entities.Helpers;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Events;
using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem.Manager;
using MTCore.Interfaces.Modem;
using MTCore.Models.Modem;
using MTInfrastructure.Helpers;
using System;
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
        internal readonly CancellationTokenSource _instanceCts;
        protected readonly CancellationToken _stopToken;
        private bool _disposed;

        // State Tracking
        private string _imei = string.Empty;
        private ModemStateEnum _currentState = ModemStateEnum.Initializing;
        private ModemSimStateEnum _simState = ModemSimStateEnum.Unknown;
        private string _networkOperator = string.Empty;
        private int _signalStrength = 0; // 0-100
        private bool _isInCall = false;
        internal bool _isInitialized = false;
        private bool _isRadioEnabled = true; // Assume enabled until proven otherwise

        // Call State Tracking
        private Task? _callMonitorTask;
        private bool _callMonitorProcessing;
        private static readonly TimeSpan DialMonitorPause = TimeSpan.FromSeconds(5);
        private bool _callMonitorPaused;
        private static readonly TimeSpan HiddenNumberDelay = TimeSpan.FromSeconds(2);
        private const uint DigitTimeoutMs = 3000;
        private const int DialCheckAttempts = 6;
        private const int DialCheckDelayMs = 500;
        private const int ReadsWithoutCall = 3;
        private const int HangUpAttempts = 3;
        private static readonly TimeSpan UntrackedCallWatch = TimeSpan.FromSeconds(5);
        private static readonly string[] NeverSentResponses = { "ERROR: Port not open", "MODEM_UNAVAILABLE" };
        private enum DialState { Listed, NotListed, Unknown }
        private readonly object _dialLock = new object();
        private TaskCompletionSource<bool>? _pendingDial;
        private ModemATCommandData? _dialCommand;
        private volatile bool _isDialCanceled;
        private long _untrackedCallUntil;
        private DateTime? _hiddenCallSince;
        private const int AnswerAttempts = 4;
        private const int AnswerRetryDelayMs = 500;
        private static readonly TimeSpan RingBeforeCall = TimeSpan.FromSeconds(5);
        private long _lastRingTicks;
        private static readonly List<string> AnswerFailures = new List<string> { "ERROR", "NO CARRIER", "NO ANSWER" };
        private readonly SemaphoreSlim _callStatusLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _answerLock = new SemaphoreSlim(1, 1);
        private volatile ModemATCommandData? _answerCommand;
        private volatile bool _isAnswerCanceled;
        private string? _currentIncomingNumber;
        private string? _currentOutgoingNumber;
        private DateTime? _ringStartTime;
        private bool _callAnswered;
        private bool _ignoreCurrentCallEndEvent = false;
        private bool _ignoreCurrentCallMissEvent = false;

        // USSD State Tracking
        private enum UssdState { None, WaitingForNetwork, WaitingForUser }
        private readonly object _ussdLock = new object();
        private UssdState _ussdState = UssdState.None;
        private int _ussdVersion;

        // Abstract Properties/Methods
        public abstract ModemTypeEnum ModemType { get; }
        protected abstract Task<bool> InitializeAudioHardwareAsync();
        protected abstract Task<bool> ConfigureAudioParametersAsync();
        protected abstract Task<bool> StartModemAudioStreamAsync();
        protected abstract Task<bool> StopModemAudioStreamAsync();
        public abstract Task<bool> ClearBufferedAudioAsync();
        protected abstract Task<FunctionReturnResult> SendModemAudioDataAsync(byte[] data);
        public abstract bool IsAudioEnabled { get; }
        public virtual VoiceHelperStateEnum VoiceHelperState => VoiceHelperStateEnum.NotUsed;
        public virtual KeyPressesModel KeyPresses => KeyPressStatus.Get(ModemType, Information.Model);
        protected virtual bool AreModemKeysUsed => true;


        // Properties
        public string IMEI => _imei;
        public ModemStateEnum State => _currentState;
        public ModemSimStateEnum SimState => _simState;
        public string NetworkOperator => _networkOperator;
        public int SignalStrength => _signalStrength;
        public bool IsInCall => _isInCall;
        public bool IsInitialized => _isInitialized;
        public bool IsUssdSessionActive => _ussdState != UssdState.None;
        public bool IsUssdReplyExpected => _ussdState == UssdState.WaitingForUser;
        public ModemInformationData Information { get; private set; } = new ModemInformationData();
        public (string Number, DateTime Since)? RingingIncomingCall => _currentIncomingNumber is string number && !_callAnswered ? (number, _ringStartTime ?? DateTime.UtcNow) : null;
        public int AudioSampleRate => _settings.AudioSampleRate;
        public int AudioBitsPerSample => _settings.AudioBitsPerSample;
        public int AudioChannels => _settings.AudioChannels;


        // Events
        public event EventHandler<CallEventArgs>? OnIncomingCall;
        public event EventHandler<CallEventArgs>? OnCallAnswered;
        public event EventHandler<CallEventArgs>? OnCallEnded;
        public event EventHandler<CallEventArgs>? OnCallMissed;
        public event EventHandler<CallEventArgs>? OnCallBusy;
        public event EventHandler<MessageEventArgs>? OnIncomingMessage;
        public event EventHandler<ModemStateEventArgs>? OnStateChanged;
        public event EventHandler<NetworkEventArgs>? OnNetworkStateChanged;
        public event EventHandler<AudioDataEventArgs>? OnAudioDataReceived; // To be forwarded by derived class
        public event EventHandler<AudioDataEventArgs>? OnAppAudioSent;
        public event EventHandler? OnAppAudioCleared;
        public event EventHandler<string>? OnCallWarning;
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
            _stopToken = _instanceCts.Token;

            RegisterCommandProcessorEvents();
        }

        private void RegisterCommandProcessorEvents()
        {
            _commandProcessor.OnRing += HandleRingFromProcessor;
            _commandProcessor.OnIncomingMessage += HandleIncomingMessageFromProcessor;
            _commandProcessor.OnDtmfReceived += HandleDtmfFromProcessor;
            _commandProcessor.OnUssdResponse += HandleUssdFromProcessor;
        }

        private void UnregisterCommandProcessorEvents()
        {
            _commandProcessor.OnRing -= HandleRingFromProcessor;
            _commandProcessor.OnIncomingMessage -= HandleIncomingMessageFromProcessor;
            _commandProcessor.OnDtmfReceived -= HandleDtmfFromProcessor;
            _commandProcessor.OnUssdResponse -= HandleUssdFromProcessor;
        }


        public Func<IModemManager, Task>? BeforeReady { get; set; }

        // Core Methods
        public virtual async Task<bool> InitializeAsync(bool setInitalizeSuccessStatus)
        {
            if (_isInitialized) return true;

            UpdateStateInternal(ModemStateEnum.Initializing);
            if (!await _commandProcessor.OpenPortAsync())
            {
                UpdateStateInternal(ModemStateEnum.Error);
                return false;
            }
            _commandProcessor.Start();

            // In case the modem is stuck in text mode, try to kill it.
            _commandProcessor.WriteToSerialPort("\x1B");
            var (disableMsgMode, _) = await _commandProcessor.SendCommandAsync("AT+CMGF=0", disableLogging: true);
            if (!disableMsgMode)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Failed basic disable SMS text mode.");
            }

            // Enable echo for reliable parsing
            await _commandProcessor.SendCommandAsync("ATE1", disableLogging: true);

            // Hang up any residual calls
            await SendIndependentCommandsAsync("EndCall", "Hanging up calls that may be left over was not fully confirmed", "AT+CVHU=0", "AT+CHUP", "ATH");

            // Basic AT communication test
            var (atOk, _) = await _commandProcessor.SendCommandAsync("AT", disableLogging: true);
            if (!atOk)
            {
                UpdateStateInternal(ModemStateEnum.Error);
                return false;
            }

            // Get IMEI
            if (!await UpdateModemInformationAsync(true))
            {
                UpdateStateInternal(ModemStateEnum.Error);
                return false;
            }

            if (BeforeReady != null) await BeforeReady(this);

            // SMS Configuration
            await SendIndependentCommandsAsync("SmsInitialization", "The SMS settings were not fully confirmed", "AT+CMGF=1", "AT+CNMI=1,2,0,0,0", "AT+CSDH=1");

            // Call Configuration
            var callCommands = new List<string> { "AT+CRC=1", "AT+CLIP=1" };
            if (ModemType != ModemTypeEnum.QuectelEG25) callCommands.Add("AT+MORING=1");
            await SendIndependentCommandsAsync("CallInitialization", "The call settings were not fully confirmed", callCommands.ToArray());

            // Start monitoring tasks
            StartStatusMonitoring();
            StartCallMonitoring();

            if (setInitalizeSuccessStatus)
            {
                _isInitialized = true;
                await LogEvent(ModemLogTypeEnum.Information, "Modem initialized successfully.");
                UpdateStateInternal(ModemStateEnum.Ready);
            }
            
            return true;
        }

        private async Task SendIndependentCommandsAsync(string name, string problem, params string[] commands)
        {
            var transaction = _commandProcessor.CreateTransaction(name);
            transaction.StopOnFailure = false;
            foreach (string text in commands)
            {
                var command = _commandProcessor.CreateCommand(text, disableLogging: true);
                command.IsSentOnce = true;
                transaction.AddCommand(command);
            }

            var (success, _) = await _commandProcessor.ExecuteTransactionAsync(transaction);
            if (!success) await LogEvent(ModemLogTypeEnum.Warning, $"{problem}: {string.Join(", ", transaction.FailedCommands)}.");
        }

        public Task LogEvent(ModemLogTypeEnum type, string message, ModemATCommandData? relatedCommand = null, bool isUserGenerated = false)
        {
            if (_modemLogger == null) return Task.CompletedTask;
            if (relatedCommand != null && relatedCommand.DisableLogging) return Task.CompletedTask;

            return _modemLogger.LogEvent(type, KeyPressMask.Hide(message), relatedCommand, isUserGenerated);
        }

        public virtual async Task<bool> UpdateModemInformationAsync(bool disableLogging = true)
        {
            try
            {
                // Try method 1: ATI command (less reliable for just IMEI)
                var (success, response) = await _commandProcessor.SendCommandAsync("ATI", timeout: 5000, isMultiLine: true, disableLogging: disableLogging);
                if (success && response.Count > 0)
                {
                    Information = ModemInformationParser.Parse(response);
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
                while (!_stopToken.IsCancellationRequested)
                {
                    try
                    {
                        if (_currentState == ModemStateEnum.Ready && _isRadioEnabled)
                        {
                            await UpdateSimStatusAsync();
                            await UpdateSignalStrengthAsync();
                            await UpdateNetworkOperatorAsync();
                        }
                        await Task.Delay(_settings.MonitoringIntervalMs, _stopToken);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        await LogEvent(ModemLogTypeEnum.Error, $"Error in status monitoring loop: {ex.Message}");
                        await Task.Delay(5000, _stopToken); // Longer delay on error
                    }
                }
            }, _stopToken).FireAndForget(_systemLogger);
        }

        private readonly ModemATCommandData SimStatusATCommand = new ModemATCommandData("AT+CPIN?", ICommandProcessor.DefaultSuccessResponses, ICommandProcessor.DefaultFailureResponses, 5000, true, true);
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

        private readonly ModemATCommandData SignalStrengthATCommand = new ModemATCommandData("AT+CSQ", ICommandProcessor.DefaultSuccessResponses, ICommandProcessor.DefaultFailureResponses, 1000, true, true);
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

        private readonly ModemATCommandData NetworkOperatorATCommand = new ModemATCommandData("AT+COPS?", ICommandProcessor.DefaultSuccessResponses, ICommandProcessor.DefaultFailureResponses, 5000, true, true);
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

        protected virtual void HandleInCallChanged(bool isInCall) { }

        protected void SetInCallState(bool inCall)
        {
            if (_isInCall != inCall)
            {
                _isInCall = inCall;
                HandleInCallChanged(inCall);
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
            _callMonitorTask = Task.Run(MonitorCallStatusAsync, _stopToken);
            _callMonitorTask.FireAndForget(_systemLogger);
        }

        private async Task MonitorCallStatusAsync()
        {
            while (!_stopToken.IsCancellationRequested)
            {
                try
                {
                    if (_callMonitorPaused || _currentState != ModemStateEnum.Ready || !_isRadioEnabled)
                    {
                        await Task.Delay(50, _stopToken);
                        continue;
                    }

                    _callMonitorProcessing = true;
                    await UpdateCallStatusInternalAsync();
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    await LogEvent(ModemLogTypeEnum.Error, $"Error in call monitoring loop: {ex.Message}");
                }
                finally
                {
                    _callMonitorProcessing = false;
                }

                try { await Task.Delay(50, _stopToken); }
                catch (OperationCanceledException) { break; }
            }
            await LogEvent(ModemLogTypeEnum.Information, "Call monitoring task finished.");
        }

        private async Task<bool> UpdateCallStatusInternalAsync()
        {
            await _callStatusLock.WaitAsync(_stopToken);
            try
            {
                return await ReadCallStatusAsync();
            }
            finally
            {
                _callStatusLock.Release();
            }
        }

        private async Task<bool> ReadCallStatusAsync()
        {
            try
            {
                var (success, response) = await _commandProcessor.SendCommandAsync(new ModemATCommandData("AT+CLCC", ICommandProcessor.DefaultSuccessResponses, ICommandProcessor.DefaultFailureResponses, timeout: 5000, isMultiLine: true, disableLogging: true));
                if (!success)
                {

                    await LogEvent(ModemLogTypeEnum.Warning, $"Failed to get call status (AT+CLCC): {string.Join("|", response)}");
                    if (Interlocked.Read(ref _untrackedCallUntil) != 0) WatchForUntrackedCall();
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
                        if (parts.Length >= 5 &&
                            int.TryParse(parts[1].Trim(), out int dir) && // 0=MO, 1=MT
                            int.TryParse(parts[2].Trim(), out int stat) &&// 0=active, 1=held, 2=dialing, 3=alerting, 4=incoming, 5=waiting, 6=disconnect
                            int.TryParse(parts[3].Trim(), out int mode) && // 0=voice, 1=data, 2=fax
                            mode == 0
                        )
                        {
                            string? number = parts.Length >= 6 && parts[5].Contains("\"") ? parts[5].Trim('"', ' ') : null;
                            if (string.IsNullOrWhiteSpace(number)) number = null; // Treat empty/whitespace number as null

                            if (dir == 0) // Outgoing (MO)
                            {
                                if (stat == 2 || stat == 3) // Dialing or Alerting
                                {
                                    foundDialingCall = true;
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

                await EndUntrackedCallAsync(GetOutgoingCalls(response).Count > 0);

                // --- State Transition Logic ---

                // Call Connected: If we newly detected an active call
                if (foundActiveCall && !_isInCall)
                {
                    SetInCallState(true);
                }

                // Call Ended: If no calls found but we thought we were in one
                if (!foundActiveCall && !foundDialingCall && !foundIncomingCall && _isInCall)
                {
                    await ResetCallStateAsync(true); // Reset state and fire OnCallEnded
                }

                if (foundIncomingCall && incomingNumber == null && _currentIncomingNumber == null)
                {
                    _hiddenCallSince ??= DateTime.UtcNow;
                    if (DateTime.UtcNow - _hiddenCallSince >= HiddenNumberDelay) incomingNumber = CallEventArgs.HiddenNumber;
                }
                else
                {
                    _hiddenCallSince = null;
                }

                // New Incoming Call: If incoming found and we didn't know about it
                if (foundIncomingCall && incomingNumber != null && _currentIncomingNumber == null)
                {
                    _currentIncomingNumber = incomingNumber;
                    _ignoreCurrentCallMissEvent = false;
                    _ringStartTime = DateTime.UtcNow;
                    _callAnswered = false;
                    OnIncomingCall?.Invoke(this, new CallEventArgs(incomingNumber, ModemCallStateEnum.Ringing, false));
                    await LogEvent(ModemLogTypeEnum.Information, $"Incoming call detected from {incomingNumber}");
                }

                // Missed Call: If we knew about an incoming call, but it's gone now and wasn't answered
                if (!foundIncomingCall && _currentIncomingNumber != null && !_callAnswered)
                {
                    string missedNumber = _currentIncomingNumber;
                    if (_ignoreCurrentCallMissEvent)
                    {
                        _ignoreCurrentCallMissEvent = false;
                    }
                    else
                    {
                        OnCallMissed?.Invoke(this, new CallEventArgs(missedNumber, ModemCallStateEnum.Missed, false));       
                    }

                    await ResetCallStateAsync(false); // Reset state without firing OnCallEnded
                    await LogEvent(ModemLogTypeEnum.Information, $"Missed call from {missedNumber}");
                }

                // Unsuccessful Outgoing Call: If we knew about outgoing, but it's gone and wasn't answered/active
                if (!foundDialingCall && !foundActiveCall && _currentOutgoingNumber != null && !_callAnswered)
                {
                    string failedNumber = _currentOutgoingNumber;
                    TimeSpan ringDuration = DateTime.UtcNow - (_ringStartTime ?? DateTime.UtcNow);
                    await Task.Delay(1000); // if the outbound call failed as soon as the atd command was sent, the app might still be in process of adding th session or connection websocket... so wait a sec here or figure out better way
                    if (ringDuration >= TimeSpan.FromSeconds(30)) // let user configure this... could be 30 could be 40 could be anything lol
                    {
                        OnCallMissed?.Invoke(this, new CallEventArgs(_currentOutgoingNumber, ModemCallStateEnum.Missed, false));
                    }
                    else if (ringDuration < DialMonitorPause + TimeSpan.FromSeconds(1)) // if less than 5 should be failure but figure out which exactly
                    {
                        // this is bad design, i guess better way is that we send event with complete data: - direction - status > all within one event
                        OnCallBusy?.Invoke(this, new CallEventArgs(_currentOutgoingNumber, ModemCallStateEnum.Failed, false));
                    }
                    else
                    {
                        OnCallBusy?.Invoke(this, new CallEventArgs(_currentOutgoingNumber, ModemCallStateEnum.Busy, false));
                    }
                    
                    await ResetCallStateAsync(true); // Treat as ended/failed
                    await LogEvent(ModemLogTypeEnum.Information, $"Outgoing call to {failedNumber} failed or was not answered.");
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
                if (_ignoreCurrentCallEndEvent)
                {
                    _ignoreCurrentCallEndEvent = false;
                }
                else
                {
                    OnCallEnded?.Invoke(this, new CallEventArgs(endedNumber, ModemCallStateEnum.Ended, wasOutgoing));
                }
                await LogEvent(ModemLogTypeEnum.Information, $"Call ended with {endedNumber}.");
            }

            _currentIncomingNumber = null;
            _currentOutgoingNumber = null;
            _ringStartTime = null;
            Interlocked.Exchange(ref _lastRingTicks, 0);
            _callAnswered = false;
            if (_isInCall)
            {
                SetInCallState(false); // Update internal state after firing event
            }
        }


        public virtual async Task<CallStartResultEnum> MakeCallAsync(string phoneNumber)
        {
            if (string.IsNullOrWhiteSpace(phoneNumber))
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot make call: Phone number is empty.");
                return CallStartResultEnum.Failed;
            }
            if (_currentState != ModemStateEnum.Ready || SimState != ModemSimStateEnum.Ready)
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"Cannot make call to {phoneNumber}: Modem not ready or SIM not ready.");
                return CallStartResultEnum.Failed;
            }

            var pendingDial = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool isBusy;
            lock (_dialLock)
            {
                isBusy = _isInCall || _currentOutgoingNumber != null || _pendingDial != null;
                if (!isBusy)
                {
                    _pendingDial = pendingDial;
                    _isDialCanceled = false;
                }
            }
            if (isBusy)
            {
                await LogEvent(ModemLogTypeEnum.Warning, $"Cannot make call to {phoneNumber}: Already in a call state.");
                return CallStartResultEnum.Failed;
            }

            bool startedCall = false;
            bool isHungUp = true;
            try
            {
                _callMonitorPaused = true;
                while (_callMonitorProcessing) await Task.Delay(50, _stopToken);

                var command = _commandProcessor.CreateCommand($"ATD{phoneNumber};", timeout: _settings.DialTimeoutMs);
                command.IsSentOnce = true;
                lock (_dialLock)
                {
                    _dialCommand = command;
                    if (_isDialCanceled) command.Abort();
                }

                var (success, response) = await _commandProcessor.SendCommandAsync(command);
                bool isNeverSent = response.Any(NeverSentResponses.Contains);
                bool isRefused = response.Any(l => l == "ERROR" || l.StartsWith("+CME ERROR") || l.StartsWith("+CMS ERROR"));
                if (!success) await LogEvent(ModemLogTypeEnum.Warning, $"The modem did not confirm the call to {phoneNumber} ({string.Join("|", response)}).");

                var state = success ? DialState.Listed : isNeverSent ? DialState.NotListed : await CheckDialedCallAsync(phoneNumber, isRefused);
                await ResetCallStateAsync(false);
                if (state == DialState.Listed)
                {
                    lock (_dialLock)
                    {
                        if (!_isDialCanceled)
                        {
                            _currentOutgoingNumber = phoneNumber;
                            _ringStartTime = DateTime.UtcNow;
                            _pendingDial = null;
                            startedCall = true;
                        }
                    }
                    if (startedCall)
                    {
                        await LogEvent(ModemLogTypeEnum.Information, $"Call initiated to {phoneNumber}");
                        return CallStartResultEnum.Started;
                    }
                }

                if (!isNeverSent && (_isDialCanceled || state == DialState.Unknown)) isHungUp = await HangUpAsync();
                if (!isNeverSent && !(isRefused && state == DialState.NotListed)) WatchForUntrackedCall();

                await LogEvent(ModemLogTypeEnum.Error, _isDialCanceled ? $"The call to {phoneNumber} was canceled while it was dialed." : $"The call to {phoneNumber} could not be started.");
                return _isDialCanceled ? CallStartResultEnum.Canceled : CallStartResultEnum.Failed;
            }
            catch (Exception ex)
            {
                isHungUp = false;
                WatchForUntrackedCall();
                await LogEvent(ModemLogTypeEnum.Error, $"Exception making call to {phoneNumber}: {ex.Message}");
                return CallStartResultEnum.Failed;
            }
            finally
            {
                lock (_dialLock)
                {
                    _dialCommand = null;
                    if (_pendingDial == pendingDial) _pendingDial = null;
                }
                pendingDial.TrySetResult(isHungUp);

                if (startedCall)
                {
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(DialMonitorPause);
                        _callMonitorPaused = false;
                    });
                }
                else
                {
                    _callMonitorPaused = false;
                }
            }
        }

        private async Task<DialState> CheckDialedCallAsync(string phoneNumber, bool isRefused)
        {
            int readsWithoutCall = 0;
            for (int attempt = 0; attempt < DialCheckAttempts; attempt++)
            {
                if (attempt > 0) await Task.Delay(DialCheckDelayMs, _stopToken);
                if (_isDialCanceled) return DialState.Unknown;

                var (success, response) = await _commandProcessor.SendCommandAsync("AT+CLCC", timeout: 2000, isMultiLine: true);
                if (!success) continue;

                var calls = GetOutgoingCalls(response);
                if (calls.Any(c => IsSameNumber(c, phoneNumber))) return DialState.Listed;
                if (calls.Count > 0) return DialState.Unknown;
                if (++readsWithoutCall >= (isRefused ? 1 : ReadsWithoutCall)) return DialState.NotListed;
            }
            return DialState.Unknown;
        }

        private static List<string> GetOutgoingCalls(List<string> response)
        {
            return response
                .Select(line => Regex.Match(line, @"^\+CLCC:\s*\d+\s*,\s*0\s*,\s*[0-3]\s*,\s*0\s*,\s*\d+(?:\s*,\s*""([^""]*)"")?"))
                .Where(match => match.Success)
                .Select(match => match.Groups[1].Value)
                .ToList();
        }

        private static bool IsSameNumber(string listed, string dialed)
        {
            string a = string.Concat(listed.Where(char.IsAsciiDigit)).TrimStart('0');
            string b = string.Concat(dialed.Where(char.IsAsciiDigit)).TrimStart('0');
            if (a.Length == 0 || a == b) return true;
            return Math.Min(a.Length, b.Length) >= 6 && (a.EndsWith(b) || b.EndsWith(a));
        }

        private async Task<bool> HangUpAsync()
        {
            for (int attempt = 0; attempt < HangUpAttempts; attempt++)
            {
                if (attempt > 0) await Task.Delay(300, _stopToken);
                if ((await _commandProcessor.SendCommandAsync("AT+CHUP")).success || (await _commandProcessor.SendCommandAsync("ATH")).success) return true;
            }
            await LogEvent(ModemLogTypeEnum.Error, "The modem did not confirm the hang-up. ModemTel will check again.");
            return false;
        }

        private void WatchForUntrackedCall()
        {
            Interlocked.Exchange(ref _untrackedCallUntil, (DateTime.UtcNow + UntrackedCallWatch).Ticks);
        }

        private async Task EndUntrackedCallAsync(bool isOutgoingCallListed)
        {
            long until = Interlocked.Read(ref _untrackedCallUntil);
            if (until == 0) return;

            if (isOutgoingCallListed && _currentOutgoingNumber == null)
            {
                WatchForUntrackedCall();
                await LogEvent(ModemLogTypeEnum.Warning, "An outgoing call that was reported as failed is still running. Ending it.");
                await HangUpAsync();
            }
            else if (_currentOutgoingNumber != null || DateTime.UtcNow.Ticks > until)
            {
                Interlocked.Exchange(ref _untrackedCallUntil, 0);
            }
        }

        public virtual async Task<CallAnswerResultEnum> AnswerCallAsync()
        {
            string? number = _currentIncomingNumber;
            if (number == null)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot answer call: No incoming call.");
                return CallAnswerResultEnum.CallerGone;
            }

            await _answerLock.WaitAsync();
            try
            {
                _isAnswerCanceled = false;
                DateTime callSeenAt = _ringStartTime ?? DateTime.UtcNow;
                DateTime ringWaitEnd = callSeenAt.AddMilliseconds(_settings.RingWaitMs);
                bool hasRingLine = ModemType != ModemTypeEnum.QuectelEG25;
                if (hasRingLine) await WaitForRingAsync(number, callSeenAt - RingBeforeCall, ringWaitEnd);

                _callMonitorPaused = true;
                while (_callMonitorProcessing) await Task.Delay(50, _stopToken);

                DateTime lastTryAt = DateTime.MinValue;
                for (int attempt = 0; attempt < AnswerAttempts || (!hasRingLine && lastTryAt < ringWaitEnd); attempt++)
                {
                    if (attempt > 0) await WaitForRingAsync(number, DateTime.UtcNow, DateTime.UtcNow.AddMilliseconds(AnswerRetryDelayMs));
                    if (_isAnswerCanceled) return CallAnswerResultEnum.HungUp;
                    if (_callAnswered) return CallAnswerResultEnum.Answered;
                    if (_currentIncomingNumber != number) return CallAnswerResultEnum.CallerGone;

                    await LogEvent(ModemLogTypeEnum.Information, attempt == 0 ? $"Answering call from {number}." : $"The call from {number} still rings. Answering it again.");
                    var command = _commandProcessor.CreateCommand("ATA", failureResponses: AnswerFailures, timeout: _settings.AnswerTimeoutMs);
                    command.HasTotalTimeout = true;
                    command.IsSentOnce = true;
                    _answerCommand = command;
                    if (_isAnswerCanceled) return CallAnswerResultEnum.HungUp;

                    lastTryAt = DateTime.UtcNow;
                    var (success, response) = await _commandProcessor.SendCommandAsync(command);
                    if (_isAnswerCanceled) return CallAnswerResultEnum.HungUp;
                    if (!success) await LogEvent(ModemLogTypeEnum.Warning, $"The modem did not confirm the answer ({string.Join("|", response)}). Checking the call.");

                    if (!await UpdateCallStatusInternalAsync())
                    {
                        await Task.Delay(300, _stopToken);
                        await UpdateCallStatusInternalAsync();
                    }
                    if (_callAnswered) return CallAnswerResultEnum.Answered;
                    if (_currentIncomingNumber != number) return CallAnswerResultEnum.CallerGone;
                    if (success) return CallAnswerResultEnum.Answered;
                }

                if (_isAnswerCanceled) return CallAnswerResultEnum.HungUp;
                await LogEvent(ModemLogTypeEnum.Error, $"The call from {number} could not be answered.");
                return CallAnswerResultEnum.Failed;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception answering call: {ex.Message}");
                return CallAnswerResultEnum.Failed;
            }
            finally
            {
                _answerCommand = null;
                _callMonitorPaused = false;
                _answerLock.Release();
            }
        }

        private async Task WaitForRingAsync(string number, DateTime since, DateTime until)
        {
            while (DateTime.UtcNow < until && Interlocked.Read(ref _lastRingTicks) < since.Ticks
                && !_isAnswerCanceled && !_callAnswered && _currentIncomingNumber == number)
            {
                await Task.Delay(50, _stopToken);
            }
        }

        public virtual async Task<bool> EndActiveCallAsync(bool disableEndCallEventForNext = false)
        {
            if (!_isInCall) // Check both in case dialing timed out but state not reset
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot end call: Not currently in an active or dialing call.");
                return false;
            }

            try
            {
                _callMonitorPaused = true;
                while (_callMonitorProcessing) await Task.Delay(50, _stopToken);

                _ignoreCurrentCallEndEvent = disableEndCallEventForNext;

                // Standard hangup command ATH
                // Some guides suggest AT+CVHU=0 first, but ATH is more universal. Add CVHU if needed.
                var (success, _) = await _commandProcessor.SendCommandAsync("AT+CVHU=0");
                if (success)
                {
                    await LogEvent(ModemLogTypeEnum.Information, "Hangup command (AT+CHUV=0) sent successfully.");
                    var (altSuccess, _) = await _commandProcessor.SendCommandAsync("ATH");
                    if (altSuccess)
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

        public virtual async Task<bool> EndRingingCallsAsync(bool disableMissCallEventForNext = false)
        {
            Task<bool>? pendingDial = null;
            lock (_dialLock)
            {
                if (_pendingDial != null)
                {
                    _isDialCanceled = true;
                    _dialCommand?.Abort();
                    pendingDial = _pendingDial.Task;
                }
            }
            if (pendingDial != null) return await pendingDial;

            if (_currentIncomingNumber == null && _currentOutgoingNumber == null)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot end ringing call: No incoming/outgoing call");
                return false;
            }

            _isAnswerCanceled = true;
            _answerCommand?.Abort();
            try
            {
                _callMonitorPaused = true;
                while (_callMonitorProcessing) await Task.Delay(50, _stopToken);

                _ignoreCurrentCallMissEvent = disableMissCallEventForNext && _currentIncomingNumber != null;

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
                if (!success) _ignoreCurrentCallMissEvent = false;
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
        public virtual async Task<FunctionReturnResult> SendMessageAsync(string phoneNumber, string message)
        {
            var result = new FunctionReturnResult();

            string number = Regex.Replace(phoneNumber ?? string.Empty, @"[\s().-]", string.Empty);
            string text = string.Concat((message ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Where(c => !char.IsControl(c) || c == '\n' || c == '\t'));
            if (!Regex.IsMatch(number, @"^\+?[0-9]{2,20}\z") || string.IsNullOrWhiteSpace(text))
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot send SMS: Phone number is not valid or message is empty.");
                result.Code = "INVALID_MESSAGE";
                result.Message = "The destination number is not valid or the message is empty";
                return result;
            }
            if (_currentState != ModemStateEnum.Ready || SimState != ModemSimStateEnum.Ready)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot send SMS: Modem or SIM not ready.");
                result.Code = "NOT_READY";
                result.Message = "The modem or its SIM card is not ready";
                return result;
            }

            try
            {
                _callMonitorPaused = true;
                while (_callMonitorProcessing) await Task.Delay(50, _stopToken);

                var (modeOk, _) = await _commandProcessor.SendCommandAsync("AT+CMGF=1");
                if (!modeOk)
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Failed to set SMS text mode (AT+CMGF=1).");
                    result.Code = "TEXT_MODE_FAILED";
                    result.Message = "The modem could not switch to SMS text mode";
                    return result;
                }

                var command = _commandProcessor.CreateCommand($"AT+CMGS=\"{number}\"", timeout: _settings.SmsConfirmationTimeoutMs, isMultiLine: true);
                command.Payload = text;
                var (sent, response) = await _commandProcessor.SendCommandAsync(command);
                if (!sent)
                {
                    string? error = response.LastOrDefault(l => l.Contains("ERROR") || l == "MODEM_UNAVAILABLE");
                    result.Code = error == null ? "NOT_CONFIRMED" : "REFUSED";
                    result.Message = error == null
                        ? "The modem did not confirm the message, so it is not known whether it was sent"
                        : $"The modem did not send the message ({error})";
                    await LogEvent(ModemLogTypeEnum.Error, $"SMS to {number}: {result.Message}");
                    return result;
                }

                await LogEvent(ModemLogTypeEnum.Information, $"SMS to {number} was sent and confirmed.");
                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Exception sending SMS to {number}: {ex.Message}");
                result.Code = "EXCEPTION";
                result.Message = "Error sending the message";
                return result;
            }
            finally
            {
                _callMonitorPaused = false;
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
                var command = _commandProcessor.CreateCommand($"AT+CMGD={index}");
                command.IsSentOnce = true;
                var (success, _) = await _commandProcessor.SendCommandAsync(command);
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
            var result = await SendModemAudioDataAsync(data); // Call derived class implementation
            if (result.Success && result.Code == null) OnAppAudioSent?.Invoke(this, new AudioDataEventArgs(data, AudioSampleRate, AudioBitsPerSample, AudioChannels));
            return result;
        }

        async Task<bool> IModemManager.ClearBufferedAudioAsync()
        {
            bool isCleared = await ClearBufferedAudioAsync(); // Call derived class implementation
            if (isCleared) OnAppAudioCleared?.Invoke(this, EventArgs.Empty);
            return isCleared;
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

        protected void RaiseCallWarning(string warning)
        {
            OnCallWarning?.Invoke(this, warning);
        }

        protected void RaiseDtmfReceived(string digit)
        {
            OnDtmfReceived?.Invoke(this, new DtmfEventArgs(digit));
            LogEvent(ModemLogTypeEnum.Unsolicited, $"{KeyPressMask.Count(1)} received").FireAndForget(_systemLogger);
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
                await LogEvent(ModemLogTypeEnum.Warning, "Key presses not sent: at least one character is not a valid key.");
                return false;
            }

            try
            {
                bool success = true;
                int sent = 0;
                foreach (char digit in digits)
                {
                    var command = _commandProcessor.CreateCommand($"AT+VTS=\"{digit}\"", timeout: DigitTimeoutMs);
                    command.IsSentOnce = true;
                    command.IsPrivate = true;
                    (success, _) = await _commandProcessor.SendCommandAsync(command);
                    if (!success) break;
                    sent++;
                }
                if (success)
                {
                    await LogEvent(ModemLogTypeEnum.Information, $"{KeyPressMask.Count(sent)} sent");
                }
                else
                {
                    await LogEvent(ModemLogTypeEnum.Warning, $"Not all key presses were confirmed: {sent} of {digits.Length}");
                }
                return success;
            }
            catch (Exception ex)
            {
                await LogEvent(ModemLogTypeEnum.Error, $"Key presses could not be sent: {ex.GetType().Name}");
                return false;
            }
        }

        // --- USSD Management Implementation ---
        public virtual async Task<(bool success, List<string>? response)> SendUssdCodeAsync(string code, string commandSource = "system")
        {
            if (string.IsNullOrWhiteSpace(code)) return (false, null);
            UssdState previousState = _ussdState;
            if (previousState == UssdState.WaitingForNetwork)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot send USSD: the network has not answered the previous request yet.");
                return (false, new List<string> { "The network has not answered the previous USSD request yet. Wait for it or cancel it." });
            }
            if (_currentState != ModemStateEnum.Ready || SimState != ModemSimStateEnum.Ready)
            {
                await LogEvent(ModemLogTypeEnum.Warning, "Cannot send USSD: Modem or SIM not ready.");
                return (false, new List<string> { "ERROR: Modem/SIM not ready" });
            }

            int version = SetUssdState(UssdState.WaitingForNetwork);
            try
            {
                await LogEvent(ModemLogTypeEnum.USSDCommand, previousState == UssdState.WaitingForUser ? $"USSD answer sent: {code}" : $"USSD code sent: {code}");
                var command = _commandProcessor.CreateCommand($"AT+CUSD=1,\"{code}\",15", timeout: 30000, isMultiLine: true, commandSource: commandSource);
                command.IsSentOnce = true;
                var (success, cmdResponse) = await _commandProcessor.SendCommandAsync(command);
                if (success) return (true, null);

                SetUssdState(previousState, version);
                await LogEvent(ModemLogTypeEnum.Error, $"The modem refused the USSD request {code}. Response: {string.Join("|", cmdResponse)}");
                return (false, cmdResponse);
            }
            catch (Exception ex)
            {
                SetUssdState(previousState, version);
                await LogEvent(ModemLogTypeEnum.Error, $"Exception sending USSD code {code}: {ex.Message}");
                return (false, new List<string> { $"ERROR: {ex.Message}" });
            }
        }

        public virtual async Task<bool> CancelUssdSessionAsync()
        {
            if (_ussdState == UssdState.None) return true;

            try
            {
                var (success, _) = await _commandProcessor.SendCommandAsync("AT+CUSD=2");
                if (success)
                {
                    SetUssdState(UssdState.None);
                    await LogEvent(ModemLogTypeEnum.Information, "USSD session canceled.");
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

        private int SetUssdState(UssdState state, int? expectedVersion = null)
        {
            int version;
            lock (_ussdLock)
            {
                if (expectedVersion.HasValue && expectedVersion.Value != _ussdVersion) return _ussdVersion;
                _ussdState = state;
                version = ++_ussdVersion;
            }

            if (state != UssdState.None) EndUssdAfterTimeoutAsync(state, version, _stopToken).FireAndForget(_systemLogger);
            return version;
        }

        private async Task EndUssdAfterTimeoutAsync(UssdState state, int version, CancellationToken stopToken)
        {
            int timeoutMs = state == UssdState.WaitingForNetwork ? _settings.UssdNetworkTimeoutMs : _settings.UssdUserTimeoutMs;
            await Task.Delay(timeoutMs, stopToken);
            if (_ussdVersion != version) return;

            await _commandProcessor.SendCommandAsync("AT+CUSD=2");
            lock (_ussdLock)
            {
                if (_ussdVersion != version) return;
                _ussdState = UssdState.None;
                _ussdVersion++;
            }

            string message = state == UssdState.WaitingForNetwork
                ? $"The network did not answer the USSD request within {timeoutMs / 1000} seconds, so it was closed. Some networks do not answer USSD on 4G."
                : $"The USSD session was closed because it was not answered within {timeoutMs / 1000} seconds.";
            OnUssdResponse?.Invoke(this, new UssdEventArgs(message, false, false));
            await LogEvent(ModemLogTypeEnum.Warning, message);
        }

        // --- General Control & Diagnostics ---
        public Task<(bool success, List<string> response)> SendCommandAsync(
           string command, uint timeout = 1000, bool isMultiLine = false, bool disableLogging = false, string commandSource = "user")
        {
            var data = _commandProcessor.CreateCommand(command, null, null, timeout, isMultiLine, disableLogging, commandSource);
            data.IsSentOnce = commandSource == "user";
            return _commandProcessor.SendCommandAsync(data);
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
        private void HandleRingFromProcessor(object? sender, EventArgs e)
        {
            Interlocked.Exchange(ref _lastRingTicks, DateTime.UtcNow.Ticks);
        }
        private void HandleIncomingMessageFromProcessor(object? sender, MessageEventArgs e)
        {
            OnIncomingMessage?.Invoke(this, e);
        }
        private void HandleDtmfFromProcessor(object? sender, DtmfEventArgs e)
        {
            if (AreModemKeysUsed) OnDtmfReceived?.Invoke(this, e);
        }
        private void HandleUssdFromProcessor(object? sender, UssdEventArgs e)
        {
            if (_ussdState == UssdState.None && !e.IsNetworkText) return;

            SetUssdState(e.IsSessionActive ? UssdState.WaitingForUser : UssdState.None);
            OnUssdResponse?.Invoke(this, e);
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
                    HandleInCallChanged(false);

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