using MTCore.Models.Modem;
using MTCore.Entities.ModemPorts;
using MTCore.Interfaces.Modem;
using MTInfrastructure.Managers.Audio;
using MTInfrastructure.Managers.Live;
using MTInfrastructure.Managers.Phone;
using MTInfrastructure.Repositories.Modem;
using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Log;
using System.Collections.Concurrent;
using MTInfrastructure.Helpers;
using MTInfrastructure.Helpers.FindModemModules;
using MTCore.Entities.Enums;
using MTInfrastructure.Managers.Modem.Simcom7600;
using MTInfrastructure.Managers.Modem.Common;
using MTCore.Entities.Modem.Manager;
using MTCore.Entities.Modem.Events;
using MTInfrastructure.Managers.Modem;
using MTInfrastructure.Managers.Modem.Quectel;

namespace MTInfrastructure.Managers.ModemPorts
{
    public class ModemPortsService
    {
        private readonly ILogger<ModemPortsService> _logger;
        private readonly ModemRepository _modemRepository;
        private readonly ModemLogsRepository _modemLogsRepository;
        private readonly QuectelVoiceBridge? _quectelVoiceBridge;
        private readonly QuectelKeyHelper? _quectelKeyHelper;
        private readonly int _audioSampleRate;

        private PhoneNumberManager? _phoneNumberManager;
        private CallManager? _callManager;
        private MessageManager? _messageManager;
        private LongSmsReceiver? _longSmsReceiver;
        private ISmsInboxStore? _smsInboxStore;
        private byte[] _smsInboxKey = Array.Empty<byte>();
        private readonly ConcurrentDictionary<string, ModemSmsInbox> _smsInboxes = new ConcurrentDictionary<string, ModemSmsInbox>();
        private LiveEventsManager? _liveEventsManager;
        private NetworkModeSwitcher? _networkModeSwitcher;
        private CallAudioManager? _callAudioManager;

        private List<string> _detectedModemsImei;
        private readonly ConcurrentDictionary<string, ModemPortInfo> _detectedModemsInfo;
        private readonly ConcurrentDictionary<string, IModemManager> _detectedModemManagers;

        private readonly ConcurrentDictionary<string, DateTime> _newlyDetectedHardwareWaitingInitialization;
        private const int InitializationDelaySeconds = 10;

        private readonly ConcurrentDictionary<string, bool> _hardwareCurrentlyInitializing;
        private readonly ConcurrentDictionary<string, ConcurrentQueue<object>> _earlySms = new ConcurrentDictionary<string, ConcurrentQueue<object>>();

        public ModemPortsService(
            ILogger<ModemPortsService> logger,
            ModemRepository modemRepository,
            ModemLogsRepository modemLogsRepository,
            QuectelVoiceBridge? quectelVoiceBridge = null,
            int audioSampleRate = 8000,
            QuectelKeyHelper? quectelKeyHelper = null
        )
        {
            if (audioSampleRate != 8000 && audioSampleRate != 16000)
                throw new ArgumentOutOfRangeException(nameof(audioSampleRate), audioSampleRate, "ModemAudio:SampleRate must be 8000 or 16000.");

            _logger = logger;
            _modemRepository = modemRepository;
            _modemLogsRepository = modemLogsRepository;
            _quectelVoiceBridge = quectelVoiceBridge;
            if (_quectelVoiceBridge != null)
            {
                _quectelVoiceBridge.OnLinkLost += () => LogHelperLink(ModemLogTypeEnum.Warning, "The connection to the helpers in the modem (adb) was lost. Calls go on. ModemTel repairs it.");
                _quectelVoiceBridge.OnLinkBack += time => LogHelperLink(ModemLogTypeEnum.Information, $"The connection to the helpers in the modem (adb) is back after about {Math.Max(1, (int)Math.Round(time.TotalSeconds))} s.");
            }
            _quectelKeyHelper = quectelKeyHelper;
            _audioSampleRate = audioSampleRate;

            _detectedModemsImei = new List<string>();
            _detectedModemsInfo = new ConcurrentDictionary<string, ModemPortInfo>();
            _detectedModemManagers = new ConcurrentDictionary<string, IModemManager>();
            _newlyDetectedHardwareWaitingInitialization = new ConcurrentDictionary<string, DateTime>();
            _hardwareCurrentlyInitializing = new ConcurrentDictionary<string, bool>();

            SetAllModemsOfflineOnStartupAsync().GetAwaiter().GetResult();
        }

        public IReadOnlyDictionary<string, ModemPortInfo> DetectedModems => _detectedModemsInfo;
        public IReadOnlyDictionary<string, IModemManager> DetectedModemManagers => _detectedModemManagers;

        public async Task WatchHelperLink()
        {
            var modems = GetQuectelModems();
            if (_quectelVoiceBridge == null || modems.Count == 0) return;
            if (await _quectelVoiceBridge.WatchLinkAsync(modems.Any(m => m.IsInCall))) await RecheckHelpers();
        }

        private List<IModemManager> GetQuectelModems()
        {
            return _detectedModemManagers.Values.Where(m => m.ModemType == ModemTypeEnum.QuectelEG25).ToList();
        }

        private void LogHelperLink(ModemLogTypeEnum type, string message)
        {
            foreach (var modem in GetQuectelModems()) modem.LogEvent(type, message).FireAndForget(_logger);
        }

        public async Task RecheckHelpers()
        {
            var modems = GetQuectelModems();
            if (_quectelVoiceBridge == null || modems.Count == 0) return;

            await _quectelVoiceBridge.RecheckAsync(modems.Any(m => m.IsInCall));
            bool isSeen = _quectelVoiceBridge.State is VoiceHelperStateEnum.Running or VoiceHelperStateEnum.NotRunning or VoiceHelperStateEnum.Unknown;
            if (isSeen && _quectelKeyHelper != null) await _quectelKeyHelper.RecheckAsync();
        }

        public void SetDependencies(PhoneNumberManager phoneNumberManager, CallManager callManager, MessageManager messageManager, LiveEventsManager liveEventsManager, NetworkModeSwitcher networkModeSwitcher, CallAudioManager callAudioManager, LongSmsReceiver longSmsReceiver, ISmsInboxStore smsInboxStore, byte[] smsInboxKey)
        {
            _smsInboxKey = smsInboxKey;
            _smsInboxStore = smsInboxStore;
            _longSmsReceiver = longSmsReceiver;
            _phoneNumberManager = phoneNumberManager;
            _callManager = callManager;
            _messageManager = messageManager;
            _liveEventsManager = liveEventsManager;
            _networkModeSwitcher = networkModeSwitcher;
            _callAudioManager = callAudioManager;
        }

        private async Task SetAllModemsOfflineOnStartupAsync()
        {
            try
            {
                var allDbModems = await _modemRepository.GetModems();
                foreach (var modem in allDbModems)
                {
                    await UpdateModemStatusInDbAsync(modem.IMEI, isConnected: false, isReady: false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error setting modems offline on startup.");
            }
        }

        private List<string> _currentHardwareModemsParentId = new List<string>();
        public async Task ScanForModemsAsync(CancellationToken cancellationToken)
        {
            IList<DetectedModemHardwareInfo> currentHardwareList;
            try
            {
                currentHardwareList = FindConnectedModemHardware();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error detecting modem hardware.");
                return;
            }

            _currentHardwareModemsParentId.Clear();
            foreach (var hardware in currentHardwareList)
            {
                _currentHardwareModemsParentId.Add(hardware.ParentIdentifier);
            }

            // Handle Disconnections
            foreach (var imei in _detectedModemsImei.ToList())
            {
                if (_detectedModemsInfo.TryGetValue(imei, out var modemInfo))
                {
                    if (!_currentHardwareModemsParentId.Contains(modemInfo.ParentIdentifier))
                    {
                        _logger.LogInformation($"Hardware ({modemInfo.ParentIdentifier}) for modem IMEI {imei} disconnected.");
                        _smsInboxes.TryRemove(imei, out _);
                        if (_detectedModemManagers.TryRemove(imei, out var modemManager))
                        {
                            await modemManager.LogEvent(ModemLogTypeEnum.Information, "Modem hardware disconnected.");
                            modemManager.Dispose();
                        }
                        _callAudioManager?.StopCall(imei);
                        _detectedModemsInfo.TryRemove(imei, out _);
                        _detectedModemsImei.RemoveAll(k => k == imei);
                        await UpdateModemStatusInDbAsync(imei, isConnected: false, isReady: false);
                        if (_callManager != null) await _callManager.HandleModemDisconnected(imei);
                    }
                }
            }

            // Process Currently Connected Hardware
            foreach (var hardwareInfo in currentHardwareList)
            {
                if (cancellationToken.IsCancellationRequested) break;

                // Check if this hardware is already managed (based on ParentIdentifier)
                var existingEntry = _detectedModemsInfo.FirstOrDefault(kvp => kvp.Value.ParentIdentifier == hardwareInfo.ParentIdentifier);
                bool alreadyManaged = !existingEntry.Equals(default(KeyValuePair<string, ModemPortInfo>));

                if (alreadyManaged)
                {
                    // Hardware still connected, check if manager is running and healthy
                    string existingImei = existingEntry.Key;
                    if (_detectedModemManagers.TryGetValue(existingImei, out var existingManager))
                    {
                        // Optional: Add a health check? e.g., send basic AT command
                        // If manager becomes unresponsive, dispose and re-initialize? (More complex)
                        // For now, assume if it exists, it's okay unless Initialize failed previously.
                        // Update ports info if changed (less likely but possible)

                        // TODO CHECK if imei is same
                        if (existingEntry.Value.ATPort != hardwareInfo.AtPort || existingEntry.Value.AudioPort != hardwareInfo.AudioPort)
                        {
                            _logger.LogWarning($"Port change detected for already managed modem {existingImei}. Reinitialization might be needed.");
                            // TODO: Handle port changes if required, might need restart/reinit logic
                            existingEntry.Value.ATPort = hardwareInfo.AtPort;
                            existingEntry.Value.AudioPort = hardwareInfo.AudioPort; // Update info
                        }
                    }
                }

                // Handle New Hardware / Re-initialization
                if (!alreadyManaged)
                {
                    // Check if we are already trying to initialize this specific hardware
                    if (_hardwareCurrentlyInitializing.ContainsKey(hardwareInfo.ParentIdentifier))
                    {
                        continue; // Skip if initialization is already in progress
                    }

                    // Check if it's newly detected and needs to wait
                    if (_newlyDetectedHardwareWaitingInitialization.TryGetValue(hardwareInfo.ParentIdentifier, out var firstSeenTime))
                    {
                        if (DateTime.UtcNow >= firstSeenTime.AddSeconds(InitializationDelaySeconds))
                        {
                            if (_newlyDetectedHardwareWaitingInitialization.TryRemove(hardwareInfo.ParentIdentifier, out _))
                            {
                                if (_hardwareCurrentlyInitializing.TryAdd(hardwareInfo.ParentIdentifier, true))
                                {
                                    try
                                    {
                                        await InitializeNewModemAsync(hardwareInfo, cancellationToken);
                                    }
                                    catch (Exception ex)
                                    {
                                        _logger.LogError(ex, $"Critical error during initialization of hardware {hardwareInfo.ParentIdentifier}.");
                                        // Log potential DB entry? Maybe mark as failed?
                                    }
                                    finally
                                    {
                                        _hardwareCurrentlyInitializing.TryRemove(hardwareInfo.ParentIdentifier, out _);
                                    }
                                }
                            }
                        }
                        // Else Still waiting for delay so we skip it
                    }
                    else
                    {
                        // First time seeing this hardware, add to waiting dictionary
                        _newlyDetectedHardwareWaitingInitialization.TryAdd(hardwareInfo.ParentIdentifier, DateTime.UtcNow);
                        _logger.LogInformation($"New hardware detected ({hardwareInfo.ParentIdentifier}, Type: {hardwareInfo.ModemType}). Waiting {InitializationDelaySeconds}s before initialization.");
                    }
                }
            }

            // Clean up Waiting List
            var waitingKeys = _newlyDetectedHardwareWaitingInitialization.Keys.ToList();
            foreach (var waitingKey in waitingKeys)
            {
                if (!_currentHardwareModemsParentId.Contains(waitingKey))
                {
                    _newlyDetectedHardwareWaitingInitialization.TryRemove(waitingKey, out _);
                }
            }

            foreach (var key in _earlySms.Keys.Where(k => !_currentHardwareModemsParentId.Contains(k)).ToList())
            {
                if (_earlySms.TryRemove(key, out var lost) && !lost.IsEmpty) _logger.LogError($"{lost.Count} SMS or parts of SMS were lost: the modem was removed before it told its IMEI.");
            }

            // Update Status for All DB Modems
            await UpdateAllDatabaseModemStatusesAsync();
        }

        private async Task InitializeNewModemAsync(DetectedModemHardwareInfo hardwareInfo, CancellationToken cancellationToken)
        {
            IModemManager? modemManager = null;
            ModemLogger? modemLogger = null;

            try
            {
                // Create common components
                var settings = new ModemSettings
                {
                    ParentPort = hardwareInfo.ParentIdentifier,
                    AtPort = hardwareInfo.AtPort,
                    AudioPort = hardwareInfo.AudioPort,
                    AudioSampleRate = _audioSampleRate
                };

                var commandProcessor = new AtCommandProcessor(_logger, settings);

                // Instantiate the correct manager based on type
                switch (hardwareInfo.ModemType)
                {
                    case ModemTypeEnum.Simcom7600:
                        modemManager = new Simcom7600ModemManager(commandProcessor, null, settings, _logger);
                        break;
                    case ModemTypeEnum.QuectelEG25:
                        modemManager = new QuectelEG25ModemManager(commandProcessor, null, settings, _logger, hardwareInfo.UacInfo, _quectelVoiceBridge, _quectelKeyHelper);
                        break;
                    default:
                        _logger.LogError($"Unsupported modem type detected: {hardwareInfo.ModemType}");
                        commandProcessor.Dispose();
                        return;
                }

                modemManager.EarlySms = _earlySms.GetOrAdd(hardwareInfo.ParentIdentifier, _ => new ConcurrentQueue<object>());
                modemManager.OnIncomingMessage += HandleModemIncomingMessage;
                modemManager.OnSmsPartReceived += HandleModemSmsPart;
                if (_networkModeSwitcher != null) modemManager.BeforeReady = _networkModeSwitcher.RestoreBeforeReady;

                // Initialize the modem manager
                bool initSuccess = await modemManager.InitializeAsync(true);

                if (initSuccess && !string.IsNullOrEmpty(modemManager.IMEI))
                {
                    // Fully initialize logger with correct IMEI now
                    modemLogger = new ModemLogger(_logger, _modemLogsRepository, modemManager.IMEI);

                    modemManager.SetModemLogger(modemLogger);

                    // Store modem info and manager instance
                    var modemInfo = new ModemPortInfo
                    {
                        IMEI = modemManager.IMEI,
                        ParentIdentifier = hardwareInfo.ParentIdentifier,
                        ATPort = hardwareInfo.AtPort,
                        AudioPort = hardwareInfo.AudioPort, // Will be null for Quectel
                        ModemType = hardwareInfo.ModemType,
                        // Add UAC info if needed
                    };

                    // Add to dictionaries *before* registering events
                    _currentHardwareModemsParentId.Add(modemInfo.ParentIdentifier);
                    _detectedModemsImei.Add(modemManager.IMEI);
                    _detectedModemsInfo.TryAdd(modemManager.IMEI, modemInfo);
                    _detectedModemManagers.TryAdd(modemManager.IMEI, modemManager);

                    if (_smsInboxStore != null)
                    {
                        _smsInboxes[modemManager.IMEI] = new ModemSmsInbox(commandProcessor, modemManager, _smsInboxStore, (id, hex) => SaveStoredSmsAsync(modemManager, id, hex), _smsInboxKey, _logger)
                    {
                        HasNumber = async () => _phoneNumberManager != null && await _phoneNumberManager.GetPhoneNumberByModemIMEI(modemManager.IMEI) != null
                    };
                    }

                    // Check/Update Database Entry
                    await CheckAndCreateModemInDbAsync(modemManager.IMEI);
                    await UpdateModemStatusInDbAsync(modemManager.IMEI, isConnected: true, isReady: modemManager.State == ModemStateEnum.Ready);

                    // Register event handlers
                    RegisterModemEvents(modemInfo, modemManager);

                    await modemManager.LogEvent(ModemLogTypeEnum.Information, "Modem initialization successful and manager started.");
                }
                else
                {
                    string reason = string.IsNullOrEmpty(modemManager.IMEI) ? "Failed to retrieve IMEI" : "Initialization method returned false";
                    _logger.LogError($"Modem initialization failed: {reason}.");
                    modemManager?.Dispose(); // Dispose manager if init failed
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Critical exception during modem initialization");

            }
        }

        private async Task CheckAndCreateModemInDbAsync(string imei)
        {
            try
            {
                var existingDbModem = await _modemRepository.GetModemByIMEI(imei);
                if (existingDbModem == null)
                {
                    await _modemRepository.InsertModem(new ModemData()
                    {
                        IMEI = imei,
                        FriendlyName = $"Modem {imei}",
                        IsEnabled = false,
                        IsReady = false,
                        IsConnected = true,
                        LastSeenReady = DateTime.UtcNow
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error checking or inserting modem {imei} in database.");
            }
        }

        private async Task UpdateAllDatabaseModemStatusesAsync()
        {
            try
            {
                var allDbModems = await _modemRepository.GetModems();

                foreach (var dbModem in allDbModems)
                {
                    bool isConnected = _detectedModemsImei.Contains(dbModem.IMEI);
                    bool isReady = false;
                    if (isConnected && _detectedModemManagers.TryGetValue(dbModem.IMEI, out var manager))
                    {
                        isReady = manager.State == ModemStateEnum.Ready;
                    }
                    // Only update DB if status differs from DB record to minimize writes
                    if (dbModem.IsConnected != isConnected || dbModem.IsReady != isReady)
                    {
                        await UpdateModemStatusInDbAsync(dbModem.IMEI, isConnected, isReady);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating database modem statuses.");
            }
        }


        private async Task UpdateModemStatusInDbAsync(string imei, bool isConnected, bool isReady)
        {
            try
            {
                // Get current status first to avoid redundant updates
                var currentModem = await _modemRepository.GetModemByIMEI(imei);
                if (currentModem == null) return; // Should not happen if CheckAndCreate worked

                bool needsUpdate = false;

                if (isConnected != currentModem.IsConnected)
                {
                    needsUpdate = true;
                    if (isConnected) await _modemRepository.UpdateModemStatusConnected(imei);
                    else await _modemRepository.UpdateModemStatusDisconnected(imei);
                }

                if (isReady != currentModem.IsReady)
                {
                    needsUpdate = true;
                    if (isReady) await _modemRepository.UpdateModemStatusOnline(imei);
                    else await _modemRepository.UpdateModemStatusOffline(imei);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Failed to update database status for modem IMEI {imei}");
            }
        }

        private void RegisterModemEvents(ModemPortInfo modemInfo, IModemManager modemManager)
        {
            if (modemInfo == null || modemManager == null)
            {
                _logger.LogError("Attempted to register events for null modem info or manager.");
                return;
            }

            if (_phoneNumberManager == null || _callManager == null || _messageManager == null)
            {
                _logger.LogError($"Cannot register events for {modemInfo.IMEI}: Dependencies not set.");
                return;
            }

            // Ensure we don't double-register
            UnregisterModemEvents(modemManager);

            // --- Register Event Handlers ---
            modemManager.OnIncomingCall += HandleModemIncomingCall;
            modemManager.OnCallAnswered += HandleModemCallAnswered;
            modemManager.OnCallEnded += HandleModemCallEnded;
            modemManager.OnCallMissed += HandleModemCallMissed;
            modemManager.OnCallBusy += HandleModemCallBusy;
            modemManager.OnStateChanged += HandleModemStateChanged;
            modemManager.OnUssdResponse += HandleModemUssdResponse;
            modemManager.OnCallWarning += HandleCallWarning;
        }
        private void UnregisterModemEvents(IModemManager modemManager)
        {
            if (modemManager == null) return;
            modemManager.OnIncomingCall -= HandleModemIncomingCall;
            modemManager.OnCallAnswered -= HandleModemCallAnswered;
            modemManager.OnCallEnded -= HandleModemCallEnded;
            modemManager.OnCallMissed -= HandleModemCallMissed;
            modemManager.OnCallBusy -= HandleModemCallBusy;
            modemManager.OnStateChanged -= HandleModemStateChanged;
            modemManager.OnUssdResponse -= HandleModemUssdResponse;
            modemManager.OnCallWarning -= HandleCallWarning;
        }


        /**
         * 
         * 
         * Event Handler Methods
         * 
         * 
        **/

        private async void HandleModemIncomingCall(object? sender, CallEventArgs args)
        {
            if (_callManager == null || _phoneNumberManager == null) return;

            if (sender is IModemManager modemManager)
            {
                var phoneNumber = await _phoneNumberManager.GetPhoneNumberByModemIMEI(modemManager.IMEI);
                if (phoneNumber != null)
                {
                    await _callManager.HandleIncomingCall(modemManager.IMEI, phoneNumber, args.PhoneNumber);
                }
                else
                {
                    await modemManager.LogEvent(ModemLogTypeEnum.Warning, $"Incoming call from {args.PhoneNumber} ignored: No phone number configured for this modem.");
                    // TODO ask user if it should be rejected if no number
                    // Reject call if no number assigned 
                    // await modemManager.EndRingingCallsAsync();
                }
            }
        }

        private async void HandleModemCallAnswered(object? sender, CallEventArgs args)
        {
            if (_callManager == null) return;

            if (sender is IModemManager modemManager)
            {
                _callAudioManager?.StartCall(modemManager);
                await _callManager.HandleCallAnswered(modemManager.IMEI);
            }
        }

        private async void HandleCallWarning(object? sender, string warning)
        {
            if (_callManager == null || sender is not IModemManager modemManager) return;
            await _callManager.AddLogToActiveCall(modemManager.IMEI, warning);
        }

        private async void HandleModemCallEnded(object? sender, CallEventArgs args)
        {
            if (sender is IModemManager modemManager)
            {
                if (_callManager == null) return;
                await _callManager.HandleCallEnded(modemManager.IMEI);
            }
        }

        private async void HandleModemCallMissed(object? sender, CallEventArgs args)
        {
            if (sender is IModemManager modemManager)
            {
                if (_callManager == null) return;
                await _callManager.HandleCallMissed(modemManager.IMEI, args.PhoneNumber);
            }
        }

        private async void HandleModemCallBusy(object? sender, CallEventArgs args)
        {
            if (sender is IModemManager modemManager)
            {
                if (_callManager == null) return;
                await _callManager.HandleCallBusy(modemManager.IMEI, args.PhoneNumber);
            }
        }

        private async void HandleModemIncomingMessage(object? sender, MessageEventArgs args)
        {
            if (sender is IModemManager modemManager)
            {
                if (_phoneNumberManager == null || _messageManager == null || args.MessageId != null) return;
                var phoneNumber = await _phoneNumberManager.GetPhoneNumberByModemIMEI(modemManager.IMEI);
                if (phoneNumber != null)
                {
                    await _messageManager.HandleIncomingMessage(modemManager.IMEI, args);
                }
                else
                {
                    await modemManager.LogEvent(ModemLogTypeEnum.Warning, $"Incoming SMS from {args.PhoneNumber} ignored: No phone number configured for this modem.");
                }
            }
        }

        public SmsStorageModel? GetSmsStorage(string imei) => _smsInboxes.GetValueOrDefault(imei)?.Usage;

        public Task CheckSmsStorages()
        {
            var ready = _smsInboxes.Where(i => _detectedModemManagers.TryGetValue(i.Key, out var modem) && modem.State == ModemStateEnum.Ready && modem.SimState == ModemSimStateEnum.Ready && !modem.IsSmsFormatRefused);
            return Task.WhenAll(ready.Select(i => i.Value.Check()).ToList());
        }

        private async Task<SmsSaveResultEnum> SaveStoredSmsAsync(IModemManager modemManager, string id, string hex)
        {
            if (_phoneNumberManager == null || _messageManager == null || _longSmsReceiver == null) return SmsSaveResultEnum.Keep;
            var phoneNumber = await _phoneNumberManager.GetPhoneNumberByModemIMEI(modemManager.IMEI);
            if (phoneNumber == null) return SmsSaveResultEnum.NoNumber;
            if (!phoneNumber.CanReceiveSms) return SmsSaveResultEnum.Discard;

            var sms = SmsPdu.Read(hex);
            if (sms == null) return SmsSaveResultEnum.Keep;
            if (sms.Reference != null) return await _longSmsReceiver.Add(modemManager.IMEI, sms) ? SmsSaveResultEnum.Saved : SmsSaveResultEnum.Keep;

            var message = new MessageEventArgs(sms.Sender, sms.Text) { MessageId = id, IsFromStorage = true, HasUnreadableText = sms.HasUnreadableText };
            if (!await _messageManager.HandleIncomingMessage(modemManager.IMEI, message)) return SmsSaveResultEnum.Keep;
            modemManager.ReportJoinedMessage(message);
            return SmsSaveResultEnum.Saved;
        }

        private async void HandleModemSmsPart(object? sender, SmsPart part)
        {
            if (sender is IModemManager modemManager && _longSmsReceiver != null) await _longSmsReceiver.Add(modemManager.IMEI, part);
        }

        private void HandleModemUssdResponse(object? sender, UssdEventArgs args)
        {
            if (sender is IModemManager modemManager)
            {
                _liveEventsManager?.Publish("modem.ussd", new { imei = modemManager.IMEI, message = args.Message, isSessionActive = args.IsSessionActive });
            }
        }

        private async void HandleModemStateChanged(object? sender, ModemStateEventArgs args)
        {
            if (sender is IModemManager modemManager)
            {
                await UpdateModemStatusInDbAsync(modemManager.IMEI, isConnected: true, isReady: args.State == ModemStateEnum.Ready);
            }
        }


        private IList<DetectedModemHardwareInfo> FindConnectedModemHardware()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                FindModemModulesWindows.Initialize();
                return FindModemModulesWindows.FindModules();
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                return FindModemModulesLinux.FindModules();
            }

            _logger.LogError("Unsupported operating system for modem hardware detection.");
            throw new PlatformNotSupportedException("Only Windows and Linux are supported to find modems.");
        }

        // Optional: Add a method to gracefully shut down all managers
        public async Task ShutdownAllModemsAsync()
        {
            _logger.LogInformation("Shutting down all active modem managers...");
            var managers = _detectedModemManagers.Values.ToList(); // Copy to avoid modification issues
            foreach (var manager in managers)
            {
                try
                {
                    manager.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, $"Error disposing modem manager for IMEI {manager.IMEI}");
                }
            }
            _currentHardwareModemsParentId.Clear();
            _detectedModemsImei.Clear();
            _detectedModemManagers.Clear();
            _detectedModemsInfo.Clear();
            // Optionally update DB status again here if needed
            _logger.LogInformation("Finished shutting down modem managers.");
        }

    }
}