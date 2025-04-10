using MTCore.Entities.Helpers;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Events;
using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem.Manager;
using MTInfrastructure.Managers.Modem.Simcom7600;
using MTInfrastructure.Repositories.Modem;
using Microsoft.Extensions.Logging;

namespace MTInfrastructure.Managers.Modem
{
    public class Simcom7600Manager : IDisposable
    {
        private readonly ILogger _logger;
        private readonly ModemLogsRepository _logsRepository;
        private readonly ModemSettings _settings;
        private ModemLogger? _modemLogger;
        private string _imei = string.Empty;
        private bool _disposed;

        // Component managers
        private Simcom7600CommandProcessor? _commandProcessor;
        private Simcom7600StateManager? _stateManager;
        private Simcom7600AudioProcessor? _audioProcessor;
        private Simcom7600CallManager? _callManager;
        private Simcom7600SmsManager? _smsManager;
        private Simcom7600UssdManager? _ussdManager;
        private Simcom7600DtmfManager? _dtmfManager;

        // Events - forwarded from specialized managers
        public event EventHandler<CallEventArgs>? OnIncomingCall;
        public event EventHandler<MessageEventArgs>? OnIncomingMessage;
        public event EventHandler<NetworkEventArgs>? OnNetworkStateChanged;
        public event EventHandler<ModemStateEventArgs>? OnStateChanged;
        public event EventHandler<AudioDataEventArgs>? OnAudioDataReceived;
        public event EventHandler<DtmfEventArgs>? OnDtmfReceived;
        public event EventHandler<UssdEventArgs>? OnUssdResponse;
        public event EventHandler<CallEventArgs>? OnCallAnswered;
        public event EventHandler<CallEventArgs>? OnCallMissed;
        public event EventHandler<CallEventArgs>? OnCallEnded;

        // Properties
        public bool IsInitialized { get; private set; }
        public bool IsEnabled => _stateManager?.IsEnabled ?? false;
        public bool IsInCall => _stateManager?.IsInCall ?? false;
        public bool IsUSSDSessionActive => _ussdManager?.IsUssdSessionActive ?? false;
        public bool IsPortOpened => _commandProcessor?.IsPortOpen ?? false;
        public bool IsAudioPortOpened => _audioProcessor?.IsAudioPortOpen ?? false;
        public string NetworkOperator => _stateManager?.NetworkOperator ?? string.Empty;
        public int SignalStrength => _stateManager?.SignalStrength ?? 0;
        public ModemSimStateEnum SimState => _stateManager?.SimState ?? ModemSimStateEnum.NotInserted;
        public ModemStateEnum State => _stateManager?.State ?? ModemStateEnum.Initializing;
        public bool IsDtmfEnabled => _dtmfManager?.IsDtmfEnabled ?? false;
        public string IMEI => _imei;
        public bool IsAudioEnabled => _audioProcessor?.IsAudioEnabled ?? false;
        public int AudioSampleRate => _audioProcessor?.AudioSampleRate ?? 8000;
        public int AudioBitsPerSample => _audioProcessor?.AudioBitsPerSample ?? 16;
        public int AudioChannels => _audioProcessor?.AudioChannels ?? 1;
        public bool IsIncomingCall => _callManager?.IsIncomingCall ?? false;

        public Simcom7600Manager(
            ILogger logger,
            ModemLogsRepository logsRepository,
            string parentPort,
            string atPort,
            string audioPort)
        {
            _logger = logger;
            _logsRepository = logsRepository;

            _settings = new ModemSettings
            {
                ParentPort = parentPort,
                AtPort = atPort,
                AudioPort = audioPort
            };
        }

        // Core Methods
        // In Initialize method of Simcom7600Manager, prioritize IMEI retrieval
        public async Task<bool> Initialize()
        {
            try
            {
                _logger.LogInformation($"Initializing modem {_settings.ParentPort}");

                // Create the command processor first
                _commandProcessor = new Simcom7600CommandProcessor(_logger, _settings);

                if (!(await _commandProcessor.OpenPort()))
                {
                    _logger.LogError($"Failed to open serial port for modem {_settings.ParentPort}");
                    return false;
                }

                _commandProcessor.Start();

                // Basic AT test
                if (!(await _commandProcessor.SendCommand("AT")).success)
                {
                    _logger.LogError($"Basic AT test failed for modem {_settings.ParentPort}");
                    return false;
                }

                // Enable echo
                if (!(await _commandProcessor.SendCommand("ATE1")).success)
                {
                    _logger.LogError($"Failed to enable echo for modem {_settings.ParentPort}");
                    return false;
                }

                // Cancel any ongoing calls
                await _commandProcessor.SendCommand("ATH");

                // Get modem IMEI
                if (!await UpdateModemInformation(false))
                {
                    _logger.LogError($"Failed to retrieve modem information for {_settings.ParentPort}");
                    return false;
                }

                // Create logger with IMEI
                _modemLogger = new ModemLogger(_logger, _logsRepository, _imei);
                _commandProcessor.SetModemLogger(_modemLogger);    

                // Create managers
                _stateManager = new Simcom7600StateManager(_commandProcessor!, _modemLogger!, _settings);
                _audioProcessor = new Simcom7600AudioProcessor(_modemLogger!, _commandProcessor!, _settings);
                _callManager = new Simcom7600CallManager(_modemLogger!, _commandProcessor!, _stateManager, _audioProcessor);
                _smsManager = new Simcom7600SmsManager(_modemLogger!, _commandProcessor!, _stateManager);
                _ussdManager = new Simcom7600UssdManager(_modemLogger!, _commandProcessor!);
                _dtmfManager = new Simcom7600DtmfManager(_modemLogger!, _commandProcessor!, _stateManager);

                if (!(await _audioProcessor.InitializeAudio()))
                {
                    await LogEvent(ModemLogTypeEnum.Error, "Failed to initialize audio");
                    return false;
                }

                // Set initial state
                await _stateManager.UpdateNetworkOperator();
                await _stateManager.UpdateSimStatus();
                await _stateManager.UpdateSignalStrength();

                // Start Managers Monitoring
                _stateManager.StartMonitoring();
                _callManager.StartCallMonitoring();

                // Register Managers Event Handlers
                RegisterEventHandlers(); 

                // SUCCESS
                IsInitialized = true;
                _stateManager?.UpdateState(ModemStateEnum.Ready);
                await LogEvent(ModemLogTypeEnum.Information, "Modem initialized successfully");
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error initializing modem {_settings.ParentPort}: {ex.Message}");
                return false;
            }
        }

        private void RegisterEventHandlers()
        {
            // Forward relevant events from components to this manager's clients
            if (_stateManager != null)
            {
                _stateManager.OnStateChanged += (sender, args) => OnStateChanged?.Invoke(this, args);
                _stateManager.OnNetworkStateChanged += (sender, args) => OnNetworkStateChanged?.Invoke(this, args);
            }

            if (_commandProcessor != null)
            {
                _commandProcessor.OnVoiceCallBeginRecieved += OnVoiceCallBeginRecieved;
                _commandProcessor.OnVoiceCallEndRecieved += OnVoiceCallEndRecieved;
            }

            if (_audioProcessor != null)
            {
                _audioProcessor.OnAudioDataReceived += (sender, args) => OnAudioDataReceived?.Invoke(this, args);
            }

            if (_callManager != null)
            {
                _callManager.OnIncomingCall += (sender, args) => OnIncomingCall?.Invoke(this, args);
                _callManager.OnCallAnswered += (sender, args) => OnCallAnswered?.Invoke(this, args);
                _callManager.OnCallMissed += (sender, args) => OnCallMissed?.Invoke(this, args);
                _callManager.OnCallEnded += (sender, args) => OnCallEnded?.Invoke(this, args);
            }

            if (_smsManager != null)
            {
                _smsManager.OnIncomingMessage += (sender, args) => OnIncomingMessage?.Invoke(this, args);
            }

            if (_dtmfManager != null)
            {
                _dtmfManager.OnDtmfReceived += (sender, args) => OnDtmfReceived?.Invoke(this, args);
            }

            if (_ussdManager != null)
            {
                _ussdManager.OnUssdResponse += (sender, args) => OnUssdResponse?.Invoke(this, args);
            }
        }

        // State Management
        public async Task<bool> UpdateModemInformation(bool disableLogging = true)
        {
            try
            {
                // Try method 1: ATI command
                var (success, response) = await _commandProcessor!.SendCommand("ATI", null, null, 5000, true, disableLogging: disableLogging);
                if (success && response.Count > 0)
                {
                    // Parse IMEI from the response
                    foreach (var line in response)
                    {
                        if (line.StartsWith("IMEI:"))
                        {
                            _imei = line.Replace("IMEI:", "").Trim();
                            return true;
                        }
                    }
                }

                // Try method 2: AT+GSN command (often more reliable for just the IMEI)
                var imeiResult = await _commandProcessor.SendCommand("AT+GSN", null, null, 5000, true, disableLogging: disableLogging);
                if (imeiResult.success && imeiResult.response.Count > 0)
                {
                    // The IMEI should be on its own line
                    foreach (var line in imeiResult.response)
                    {
                        // IMEI is typically 15 digits
                        if (line.Length >= 15 && line.All(char.IsDigit))
                        {
                            _imei = line.Trim();
                            return true;
                        }
                    }
                }

                // Try method 3: AT+CGSN command (another way to get IMEI)
                var cgsn = await _commandProcessor.SendCommand("AT+CGSN", null, null, 5000, true, disableLogging: disableLogging);
                if (cgsn.success && cgsn.response.Count > 0)
                {
                    foreach (var line in cgsn.response)
                    {
                        if (line.Length >= 15 && line.All(char.IsDigit))
                        {
                            _imei = line.Trim();
                            return true;
                        }
                    }
                }

                _logger.LogError("Failed to get IMEI from modem");
                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error retrieving modem information: {ex.Message}");
                return false;
            }
        }

        // Call Unsoclicated Responses
        public async void OnVoiceCallBeginRecieved(object sender, object? data)
        {
            if (_audioProcessor != null)
            {
                await _audioProcessor.StartAudioProcessing();
            }
        }
        public async void OnVoiceCallEndRecieved(object sender, object? data)
        {
            if (_audioProcessor != null)
            {
                await _audioProcessor.StopAudioProcessing();
            }
        }

        // Call Management
        public async Task<bool> MakeCall(string phoneNumber)
        {
            if (_callManager == null)
                return false;

            return await _callManager.MakeCall(phoneNumber);
        }

        public async Task<bool> AnswerCall()
        {
            if (_callManager == null)
                return false;

            return await _callManager.AnswerCall();
        }

        public async Task<bool> EndActiveCall()
        {
            if (_callManager == null)
                return false;

            return await _callManager.EndActiveCall();
        }

        public async Task<bool> EndRingingCalls()
        {
            if (_callManager == null)
                return false;

            return await _callManager.EndRingingCalls();
        }

        // SMS Management
        public async Task<bool> SendMessage(string phoneNumber, string message)
        {
            if (_smsManager == null)
                return false;

            return await _smsManager.SendMessage(phoneNumber, message);
        }

        public async Task<List<ModemSmsData>> ReadMessages(bool unreadOnly = false)
        {
            if (_smsManager == null)
                return new List<ModemSmsData>();

            return await _smsManager.ReadMessages(unreadOnly);
        }

        public async Task<bool> DeleteMessage(int index)
        {
            if (_smsManager == null)
                return false;

            return await _smsManager.DeleteMessage(index);
        }

        public async Task<bool> DeleteAllMessages()
        {
            if (_smsManager == null)
                return false;

            return await _smsManager.DeleteAllMessages();
        }

        // Audio Control
        public async Task<FunctionReturnResult> SendAudioData(byte[] data)
        {
            var result = new FunctionReturnResult();

            var sendResult = await _audioProcessor!.SendAudioData(data);
            if (!sendResult.Success)
            {
                result.Code = "SendAudioData:" + sendResult.Code;
                result.Message = sendResult.Message;
                return result;
            }

            result.Success = true;
            return result;
        }

        public async Task<bool> SetAudioVolume(int volume)
        {
            if (_audioProcessor == null)
                return false;

            return await _audioProcessor.SetAudioVolume(volume);
        }

        // DTMF Methods
        public async Task<bool> EnableDtmf()
        {
            if (_dtmfManager == null)
                return false;

            return await _dtmfManager.EnableDtmf();
        }

        public async Task<bool> DisableDtmf()
        {
            if (_dtmfManager == null)
                return false;

            return await _dtmfManager.DisableDtmf();
        }

        public async Task<bool> SendDtmf(string digits)
        {
            if (_dtmfManager == null)
                return false;

            return await _dtmfManager.SendDtmf(digits);
        }

        // USSD Methods
        public async Task<(bool success, List<string>? response)> SendUssdCode(string code, string commandSource = "system")
        {
            if (_ussdManager == null)
                return (false, null);

            // Pass the commandSource to the USSD manager
            return await _ussdManager.SendUssdCode(code, commandSource);
        }

        public async Task<bool> CancelUssdSession()
        {
            if (_ussdManager == null)
                return false;

            return await _ussdManager.CancelUssdSession();
        }

        // Modem Control
        public bool ClosePort()
        {
            if (_commandProcessor == null)
                return false;

            _commandProcessor.ClosePort();
            return true;
        }

        public bool CloseAudioPort()
        {
            if (_audioProcessor == null)
                return false;

            _audioProcessor.CloseAudioPort();
            return true;
        }

        public async Task<bool> Enable()
        {
            if (_commandProcessor == null)
                return false;

            try
            {
                await _modemLogger!.LogEvent(ModemLogTypeEnum.Information, "Enabling modem");

                // Enable radio functionality
                var success = (await _commandProcessor.SendCommand("AT+CFUN=1")).success;
                if (success)
                {
                    _stateManager!.UpdateState(ModemStateEnum.Ready);
                    await _modemLogger.LogEvent(ModemLogTypeEnum.Information, "Modem enabled");
                }
                return success;
            }
            catch (Exception ex)
            {
                await _modemLogger!.LogEvent(ModemLogTypeEnum.Error, $"Error enabling modem: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> Disable()
        {
            if (_commandProcessor == null)
                return false;

            try
            {
                await _modemLogger!.LogEvent(ModemLogTypeEnum.Information, "Disabling modem");

                // Disable radio functionality
                var success = (await _commandProcessor.SendCommand("AT+CFUN=0")).success;
                if (success)
                {
                    _stateManager!.UpdateState(ModemStateEnum.Disabled);
                    await _modemLogger.LogEvent(ModemLogTypeEnum.Information, "Modem disabled");
                }
                return success;
            }
            catch (Exception ex)
            {
                await _modemLogger!.LogEvent(ModemLogTypeEnum.Error, $"Error disabling modem: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> Restart()
        {
            if (_commandProcessor == null)
                return false;

            try
            {
                await _modemLogger!.LogEvent(ModemLogTypeEnum.Information, "Restarting modem");

                // Reset the modem
                var success = (await _commandProcessor.SendCommand("AT+CFUN=1,1", timeout: 10000)).success;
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
                await _modemLogger!.LogEvent(ModemLogTypeEnum.Error, $"Error restarting modem: {ex.Message}");
                return false;
            }
        }

        // Direct command access
        public async Task<(bool success, List<string> response)> SendCommand(
            string command,
            uint timeout = 1000,
            bool isMultiLine = false,
            bool disableLogging = false,
            string commandSource = "user")
        {
            if (_commandProcessor == null)
                return (false, new List<string>());

            return await _commandProcessor.SendCommand(
                command,
                // todo we do not ask function parent for success responses or failuter responses
                null, 
                null,
                timeout,
                isMultiLine,
                disableLogging,
                commandSource);
        }

        // Logger
        public async Task LogEvent(ModemLogTypeEnum type, string message, ModemATCommandData? relatedCommand = null, bool isUserGenerated = false)
        {
            if (relatedCommand != null && relatedCommand.DisableLogging) return;

            if (_modemLogger == null)
            {
                _logger.LogInformation($"Modem {_settings.ParentPort}: {message}");
                return;
            }

            await _modemLogger.LogEvent(type, message, relatedCommand, isUserGenerated);
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;

                // Dispose components in reverse order of creation
                _dtmfManager?.Dispose();
                _audioProcessor?.Dispose();
                _callManager?.Dispose();
                _stateManager?.Dispose();
                _commandProcessor?.Dispose();

                IsInitialized = false;
            }
        }
    }
}
