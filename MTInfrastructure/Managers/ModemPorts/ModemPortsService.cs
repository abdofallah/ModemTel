using MTCore.Entities.ModemPorts;
using MTCore.Interfaces.Modem;
using MTInfrastructure.Managers.Phone;
using MTInfrastructure.Repositories.Modem;
using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Log;
using System.Collections.Concurrent;
using MTInfrastructure.Helpers.FindModemModules;
using MTCore.Entities.Enums;
using MTInfrastructure.Managers.Modem.Simcom7600;
using MTInfrastructure.Managers.Modem.Common;
using MTCore.Entities.Modem.Manager;
using MTCore.Entities.Modem.Events;
using MTInfrastructure.Managers.Modem;

namespace MTInfrastructure.Managers.ModemPorts
{
    public class ModemPortsService
    {
        private readonly ILogger<ModemPortsService> _logger;
        private readonly ModemRepository _modemRepository;
        private readonly ModemLogsRepository _modemLogsRepository;

        private PhoneNumberManager? _phoneNumberManager;
        private CallManager? _callManager;
        private MessageManager? _messageManager;

        private readonly ConcurrentDictionary<string, ModemPortInfo> _detectedModemsInfo;
        private readonly ConcurrentDictionary<string, IModemManager> _detectedModemManagers;

        private readonly ConcurrentDictionary<string, DateTime> _newlyDetectedHardwareWaitingInitialization;
        private const int InitializationDelaySeconds = 15;

        private readonly ConcurrentDictionary<string, bool> _hardwareCurrentlyInitializing;


        public ModemPortsService(
            ILogger<ModemPortsService> logger,
            ModemRepository modemRepository,
            ModemLogsRepository modemLogsRepository
        )
        {
            _logger = logger;
            _modemRepository = modemRepository;
            _modemLogsRepository = modemLogsRepository;

            _detectedModemsInfo = new ConcurrentDictionary<string, ModemPortInfo>();
            _detectedModemManagers = new ConcurrentDictionary<string, IModemManager>();
            _newlyDetectedHardwareWaitingInitialization = new ConcurrentDictionary<string, DateTime>();
            _hardwareCurrentlyInitializing = new ConcurrentDictionary<string, bool>();

            SetAllModemsOfflineOnStartupAsync().GetAwaiter().GetResult();
        }

        public IReadOnlyDictionary<string, ModemPortInfo> DetectedModems => _detectedModemsInfo;
        public IReadOnlyDictionary<string, IModemManager> DetectedModemManagers => _detectedModemManagers;

        public void SetDependencies(PhoneNumberManager phoneNumberManager, CallManager callManager, MessageManager messageManager)
        {
            _phoneNumberManager = phoneNumberManager;
            _callManager = callManager;
            _messageManager = messageManager;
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

        public async Task ScanForModemsAsync(CancellationToken cancellationToken)
        {
            List<DetectedModemHardwareInfo> currentHardwareList;
            try
            {
                currentHardwareList = FindConnectedModemHardware();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error detecting modem hardware.");
                return;
            }

            var currentHardwareIds = currentHardwareList.Select(h => h.ParentIdentifier).ToHashSet();
            var currentlyManagedImeis = _detectedModemManagers.Keys.ToList();

            // Handle Disconnections
            foreach (var imei in currentlyManagedImeis)
            {
                if (_detectedModemsInfo.TryGetValue(imei, out var modemInfo))
                {
                    // If the hardware identifier associated with this IMEI is no longer found...
                    if (!currentHardwareIds.Contains(modemInfo.ParentIdentifier))
                    {
                        _logger.LogInformation($"Hardware ({modemInfo.ParentIdentifier}) for modem IMEI {imei} disconnected.");
                        if (_detectedModemManagers.TryRemove(imei, out var modemManager))
                        {
                            await modemManager.LogEvent(ModemLogTypeEnum.Information, "Modem hardware disconnected.");
                            modemManager.Dispose(); // Dispose the manager resources
                        }
                        _detectedModemsInfo.TryRemove(imei, out _); // Remove from info dict
                        await UpdateModemStatusInDbAsync(imei, isConnected: false, isReady: false); // Mark offline in DB
                    }
                }
                else
                {
                    // Inconsistency: Manager exists but info doesn't. Remove manager.
                    if (_detectedModemManagers.TryRemove(imei, out var modemManager))
                    {
                        _logger.LogWarning($"Removed modem manager for IMEI {imei} due to missing info entry.");
                        modemManager.Dispose();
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
                        if (existingEntry.Value.ATPort != hardwareInfo.AtPort || existingEntry.Value.AudioPort != hardwareInfo.AudioPort)
                        {
                            _logger.LogWarning($"Port change detected for already managed modem {existingImei}. Reinitialization might be needed.");
                            // TODO: Handle port changes if required, might need restart/reinit logic
                            existingEntry.Value.ATPort = hardwareInfo.AtPort;
                            existingEntry.Value.AudioPort = hardwareInfo.AudioPort; // Update info
                        }
                    }
                    else
                    {
                        // Inconsistency: Info exists but manager doesn't. Attempt re-initialization.
                        _logger.LogWarning($"Manager missing for already known hardware {hardwareInfo.ParentIdentifier} (IMEI {existingImei}). Will attempt re-initialization.");
                        _detectedModemsInfo.TryRemove(existingImei, out _); // Remove stale info
                        // Let it fall through to the initialization logic below
                        alreadyManaged = false;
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
                if (!currentHardwareIds.Contains(waitingKey))
                {
                    _newlyDetectedHardwareWaitingInitialization.TryRemove(waitingKey, out _);
                }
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
                    AudioPort = hardwareInfo.AudioPort ?? (hardwareInfo.UacInfo?.UsbDeviceId ?? null)
                };
                var commandProcessor = new AtCommandProcessor(_logger, settings);

                // Instantiate the correct manager based on type
                switch (hardwareInfo.ModemType)
                {
                    case ModemTypeEnum.Simcom7600:
                        settings.AudioSampleRate = 16000;
                        modemManager = new Simcom7600ModemManager(commandProcessor, null, settings, _logger);
                        break;
                    case ModemTypeEnum.QuectelEG25:
                        //if (hardwareInfo.UacInfo == null)
                        //{
                        //    await preliminaryModemLogger.LogEvent(ModemLogTypeEnum.Error, "Cannot initialize Quectel EG25: UAC Info is missing.");
                        //    commandProcessor.Dispose();
                        //    return;
                        //}
                        //modemManager = new QuectelEG25ModemManager(commandProcessor, preliminaryModemLogger, settings, _logger, hardwareInfo.UacInfo);
                        //break;
                    default:
                        _logger.LogError($"Unsupported modem type detected: {hardwareInfo.ModemType}");
                        commandProcessor.Dispose();
                        return;
                }

                // Initialize the modem manager
                bool initSuccess = await modemManager.InitializeAsync();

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
                    _detectedModemsInfo.TryAdd(modemManager.IMEI, modemInfo);
                    _detectedModemManagers.TryAdd(modemManager.IMEI, modemManager);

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
                var currentlyManagedImeis = _detectedModemManagers.Keys.ToHashSet();

                foreach (var dbModem in allDbModems)
                {
                    bool isConnected = currentlyManagedImeis.Contains(dbModem.IMEI);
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
            modemManager.OnIncomingMessage += HandleModemIncomingMessage;
            modemManager.OnStateChanged += HandleModemStateChanged;
        }
        private void UnregisterModemEvents(IModemManager modemManager)
        {
            if (modemManager == null) return;
            modemManager.OnIncomingCall -= HandleModemIncomingCall;
            modemManager.OnCallAnswered -= HandleModemCallAnswered;
            modemManager.OnCallEnded -= HandleModemCallEnded;
            modemManager.OnCallMissed -= HandleModemCallMissed;
            modemManager.OnIncomingMessage -= HandleModemIncomingMessage;
            modemManager.OnStateChanged -= HandleModemStateChanged;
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
            if (sender is IModemManager modemManager)
            {
                if (_phoneNumberManager == null || _callManager == null) return;
                var phoneNumber = await _phoneNumberManager.GetPhoneNumberByModemIMEI(modemManager.IMEI);
                if (phoneNumber != null)
                {
                    await _callManager.HandleIncomingCall(modemManager.IMEI, args.PhoneNumber);
                }
                else
                {
                    await modemManager.LogEvent(ModemLogTypeEnum.Warning, $"Incoming call from {args.PhoneNumber} ignored: No phone number configured for this modem.");
                    // TODO ask user if it should be rejected if no number
                    // Reject call if no number assigned 
                    await modemManager.EndRingingCallsAsync(); 
                }
            }
        }

        private async void HandleModemCallAnswered(object? sender, CallEventArgs args)
        {
            if (sender is IModemManager modemManager)
            {
                if (_callManager == null) return;
                await _callManager.HandleCallAnswered(modemManager.IMEI);
            }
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

        private async void HandleModemIncomingMessage(object? sender, MessageEventArgs args)
        {
            if (sender is IModemManager modemManager)
            {
                if (_phoneNumberManager == null || _messageManager == null) return;
                var phoneNumber = await _phoneNumberManager.GetPhoneNumberByModemIMEI(modemManager.IMEI);
                if (phoneNumber != null)
                {
                    await _messageManager.HandleIncomingMessage(modemManager.IMEI, args.PhoneNumber, args.Message);
                }
                else
                {
                    await modemManager.LogEvent(ModemLogTypeEnum.Warning, $"Incoming SMS from {args.PhoneNumber} ignored: No phone number configured for this modem.");
                }
            }
        }

        private async void HandleModemStateChanged(object? sender, ModemStateEventArgs args)
        {
            if (sender is IModemManager modemManager)
            {
                await UpdateModemStatusInDbAsync(modemManager.IMEI, isConnected: true, isReady: args.State == ModemStateEnum.Ready);
            }
        }


        private List<DetectedModemHardwareInfo> FindConnectedModemHardware()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return new List<DetectedModemHardwareInfo>()
                {
                    new DetectedModemHardwareInfo()
                    {
                        AtPort = "COM43",
                        AudioPort = "COM41",
                        ModemType = ModemTypeEnum.Simcom7600,
                        ParentIdentifier = "SJIHUIAFUHIAFUIASFUIASUFI"
                    }
                };
                //FindModemModulesWindows.Initialize();
                // MEMORY LEAK WARNING
                //return FindModemModulesWindows.FindModules();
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
            _detectedModemManagers.Clear();
            _detectedModemsInfo.Clear();
            // Optionally update DB status again here if needed
            _logger.LogInformation("Finished shutting down modem managers.");
        }

    }
}