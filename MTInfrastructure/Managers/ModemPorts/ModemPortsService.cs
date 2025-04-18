using MTCore.Entities.ModemPorts;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Modem;
using MTInfrastructure.Managers.Phone;
using MTInfrastructure.Repositories.Modem;
using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices;
using System.Diagnostics;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Log;
using System.Collections.Concurrent;

namespace MTInfrastructure.Managers.ModemPorts
{
    public class ModemPortsService
    {
        private readonly ILogger<ModemPortsService> _logger;
        private readonly ModemRepository _modemRepository;
        private readonly ModemLogsRepository _modemLogsRepository;

        private PhoneNumberManager _phoneNumberManager;
        private CallManager _callManager;
        private MessageManager _messageManager;

        private static FindSimcomModules FindSimcomModuleHelper = new FindSimcomModules();

        private Dictionary<string, ModemPortInfo> _detectedModems;
        private Dictionary<string, Simcom7600Manager> _detectedModemsManagers;

        private readonly ConcurrentDictionary<string, DateTime> _newlyDetectedPortsWaitingInitialization;
        private const int InitializationDelaySeconds = 15;

        public ModemPortsService(
            ILogger<ModemPortsService> logger,
            ModemRepository modemRepository,
            ModemLogsRepository modemLogsRepository
        )
        {
            _logger = logger;
            _modemRepository = modemRepository;
            _modemLogsRepository = modemLogsRepository;

            _detectedModems = new Dictionary<string, ModemPortInfo>();
            _detectedModemsManagers = new Dictionary<string, Simcom7600Manager>();

            _newlyDetectedPortsWaitingInitialization = new ConcurrentDictionary<string, DateTime>();

            // set offline status all modems when app launch
            var getAllDatabaseModems = _modemRepository.GetModems().GetAwaiter().GetResult();
            foreach (var modem in getAllDatabaseModems)
            {
                UpdateModemStatus(modem.IMEI, isConnected: false, isReady: false).GetAwaiter().GetResult();
            }
        }

        public IReadOnlyDictionary<string, ModemPortInfo> DetectedModems => _detectedModems;
        public IReadOnlyDictionary<string, Simcom7600Manager> DetectedModemsManagers => _detectedModemsManagers;

        public void SetDependencies(PhoneNumberManager phoneNumberManager, CallManager callManager, MessageManager messageManager)
        {
            _phoneNumberManager = phoneNumberManager;
            _callManager = callManager;
            _messageManager = messageManager;
        }

        public async Task ScanForModems(CancellationToken cancellationToken)
        {
            try
            {
                var simcomPorts = FindSimcomPorts();
                var currentPhysicalPorts = simcomPorts.Select(p => (p.parentPort + p.ATPort)).ToHashSet();

                var currentDetectedList = new Dictionary<string, ModemPortInfo>();
                var currentDetectedListManagers = new Dictionary<string, Simcom7600Manager>();

                var portsToRemoveFromWaiting = _newlyDetectedPortsWaitingInitialization.Keys
                    .Where(waitingPort => !currentPhysicalPorts.Contains(waitingPort))
                    .ToList();

                foreach (var portToRemove in portsToRemoveFromWaiting)
                {
                    _newlyDetectedPortsWaitingInitialization.TryRemove(portToRemove, out _);
                }

                foreach (var modemPorts in simcomPorts)
                {
                    var existingModem = _detectedModems.Values
                        .FirstOrDefault(m => (m.ParentPort == modemPorts.parentPort && m.ATPort == modemPorts.ATPort));

                    if (existingModem != null)
                    {
                        var existingModemManager = _detectedModemsManagers[existingModem.IMEI];
                        if (existingModemManager.State == ModemStateEnum.Ready)
                        {
                            var previousImei = existingModem.IMEI;
                            await existingModemManager.UpdateModemInformation();

                            if (existingModemManager.IMEI != previousImei)
                            {
                                await existingModemManager.LogEvent(ModemLogTypeEnum.Warning, $"IMEI change detected for modem at port {modemPorts.parentPort} with at port {modemPorts.ATPort}. Restarting modem manager.");
                                await existingModemManager.Restart();
                                continue;
                            }

                            currentDetectedList.TryAdd(existingModem.IMEI, existingModem);
                            currentDetectedListManagers.TryAdd(existingModem.IMEI, existingModemManager);
                        }
                    }
                    else
                    {
                        if (_newlyDetectedPortsWaitingInitialization.TryGetValue((modemPorts.parentPort + modemPorts.ATPort), out var firstSeenTime))
                        {
                            if (DateTime.UtcNow >= firstSeenTime.AddSeconds(InitializationDelaySeconds))
                            {
                                if (_newlyDetectedPortsWaitingInitialization.TryRemove((modemPorts.parentPort + modemPorts.ATPort), out _))
                                {
                                    var (modemInfo, modemManager) = await InitializeModem(modemPorts);
                                    if (modemInfo != null)
                                    {
                                        Stopwatch stopwatch = Stopwatch.StartNew();
                                        bool imeiReceived = false;
                                        while (stopwatch.ElapsedMilliseconds < 5000)
                                        {
                                            if (!string.IsNullOrWhiteSpace(modemManager.IMEI))
                                            {
                                                imeiReceived = true;
                                                break;
                                            }
                                            await Task.Delay(100, cancellationToken);
                                            if (cancellationToken.IsCancellationRequested) break;
                                        }
                                        stopwatch.Stop();

                                        if (!imeiReceived || string.IsNullOrWhiteSpace(modemManager.IMEI))
                                        {
                                            modemManager.Dispose();
                                            await modemManager.LogEvent(ModemLogTypeEnum.Error, $"Modem initialized but IMEI detection timed out at port {modemPorts.parentPort}");
                                            continue;
                                        }

                                        modemInfo.IMEI = modemManager.IMEI;

                                        var modemWithImeiInDatabase = await _modemRepository.GetModemByIMEI(modemInfo.IMEI);
                                        if (modemWithImeiInDatabase == null)
                                        {
                                            // Removed logging
                                            await _modemRepository.InsertModem(new ModemData()
                                            {
                                                IMEI = modemInfo.IMEI,
                                                FriendlyName = "",
                                                IsEnabled = false,
                                                IsReady = false,
                                                IsConnected = true,
                                                LastSeenReady = DateTime.UtcNow
                                            });
                                        }
                                        else
                                        {
                                            await UpdateModemStatus(modemInfo.IMEI, isConnected: true, isReady: false);
                                        }

                                        // todo make sure both added
                                        currentDetectedList.TryAdd(modemInfo.IMEI, modemInfo);
                                        currentDetectedListManagers.TryAdd(modemInfo.IMEI, modemManager);

                                        RegisterModemEvents(modemInfo, modemManager);

                                        await modemManager.LogEvent(ModemLogTypeEnum.Information, "Modem initalized and ready!");
                                    }
                                }
                            }
                        }
                        else
                        {
                            _newlyDetectedPortsWaitingInitialization.TryAdd((modemPorts.parentPort + modemPorts.ATPort), DateTime.UtcNow);
                        }
                    }
                }

                var disconnectedInitializedModems = _detectedModems
                    .Where(kvp => !currentDetectedList.ContainsKey(kvp.Key))
                    .ToList();

                foreach (var kvp in disconnectedInitializedModems)
                {
                    if (!_newlyDetectedPortsWaitingInitialization.ContainsKey(kvp.Value.ParentPort) &&
                        !currentPhysicalPorts.Contains((kvp.Value.ParentPort + kvp.Value.ATPort)))
                    {
                        var modemManager = _detectedModemsManagers[kvp.Key];
                        modemManager.Dispose();

                        // should this call be after dispose?
                        await modemManager.LogEvent(ModemLogTypeEnum.Information, $"Modem disconnected.");
                    }
                }

                var allDbModems = await _modemRepository.GetModems();
                foreach (var dbModem in allDbModems)
                {
                    bool isConnected = false;
                    bool isReady = false;
                    string? parentPort = null;
                    string? atPort = null;

                    if (currentDetectedList.TryGetValue(dbModem.IMEI, out var activeModemInfo) && currentDetectedListManagers.TryGetValue(dbModem.IMEI, out var activeModemManager))
                    {
                        isConnected = true;
                        isReady = activeModemManager.State == ModemStateEnum.Ready;
                        parentPort = activeModemInfo.ParentPort;
                        atPort = activeModemInfo.ATPort;
                    }
                    else
                    {
                        var previousState = _detectedModems.TryGetValue(dbModem.IMEI, out var prevInfo) ? prevInfo : null;
                        if (previousState != null && currentPhysicalPorts.Contains((previousState.ParentPort + previousState.ATPort)))
                        {
                            isConnected = true;
                            isReady = false;
                            parentPort = previousState.ParentPort;
                            atPort = previousState.ATPort;
                        }
                        else
                        {
                            isConnected = false;
                            isReady = false;
                        }
                    }

                    string? associatedPort = (parentPort + atPort);
                    if (associatedPort == null)
                    {
                        if (_detectedModems.TryGetValue(dbModem.IMEI, out var oldInfo))
                        {
                            associatedPort = oldInfo.ParentPort + oldInfo.ATPort;
                        }
                    }

                    if (associatedPort != null && currentPhysicalPorts.Contains(associatedPort))
                    {
                        isConnected = true;
                    }
                    else if (!string.IsNullOrEmpty(associatedPort) && _newlyDetectedPortsWaitingInitialization.ContainsKey(associatedPort))
                    {
                        isConnected = true;
                    }


                    await UpdateModemStatus(dbModem.IMEI, isConnected, isReady);
                }

                _detectedModems = currentDetectedList;
                _detectedModemsManagers = currentDetectedListManagers;

            }
            catch (OperationCanceledException) { /* Ignore */ }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error scanning for modems");
            }
        }

        private async Task UpdateModemStatus(string imei, bool isConnected, bool isReady)
        {
            try
            {
                if (isConnected)
                {
                    await _modemRepository.UpdateModemStatusConnected(imei);
                }
                else
                {
                    await _modemRepository.UpdateModemStatusDisconnected(imei);
                }

                if (isReady)
                {
                    await _modemRepository.UpdateModemStatusOnline(imei);
                }
                else
                {
                    await _modemRepository.UpdateModemStatusOffline(imei);
                }

            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update modem status for IMEI {IMEI}", imei);
            }
        }

        private async Task<(ModemPortInfo? portModemInfo, Simcom7600Manager? portModemManager)> InitializeModem((string parentPort, string AudioPort, string ATPort) ports)
        {
            Simcom7600Manager modemManager = new Simcom7600Manager(_logger, _modemLogsRepository, ports.parentPort, ports.ATPort, ports.AudioPort);

            try
            {
                var initResult = await modemManager.Initialize();
                if (initResult)
                {
                    var modemInfo = new ModemPortInfo
                    {
                        IMEI = modemManager.IMEI,
                        ParentPort = ports.parentPort,
                        AudioPort = ports.AudioPort,
                        ATPort = ports.ATPort
                    };
                    return (modemInfo, modemManager);
                }
                else
                {
                    modemManager.Dispose();
                    return (null, null);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Exception during modem initialization for AT port {ATPort}", ports.ATPort);
                modemManager.Dispose();
                return (null, null);
            }
        }

        private void RegisterModemEvents(ModemPortInfo modemInfo, Simcom7600Manager modemManager)
        {
            if (modemInfo == null || modemManager == null)
                return;

            // Incoming call events
            modemManager.OnIncomingCall += async (sender, args) =>
            {
                // Get the phone number associated with this modem
                var phoneNumber = await _phoneNumberManager.GetPhoneNumberByModemIMEI(modemInfo.IMEI);
                if (phoneNumber == null)
                {
                    return;
                }

                await _callManager.HandleIncomingCall(modemInfo.IMEI, args.PhoneNumber);
            };

            // Call answered events
            modemManager.OnCallAnswered += async (sender, args) =>
            {
                await _callManager.HandleCallAnswered(modemInfo.IMEI);
            };

            // Call ended events
            modemManager.OnCallEnded += async (sender, args) =>
            {
                await _callManager.HandleCallEnded(modemInfo.IMEI);
            };

            // Call missed events
            modemManager.OnCallMissed += async (sender, args) =>
            {
                await _callManager.HandleCallMissed(modemInfo.IMEI, args.PhoneNumber);
            };

            // Incoming message events
            modemManager.OnIncomingMessage += async (sender, args) =>
            {
                await _messageManager.HandleIncomingMessage(modemInfo.IMEI, args.PhoneNumber, args.Message);
            };
        }

        private List<(string parentPort, string AudioPort, string ATPort)> FindSimcomPorts()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return FindSimcomModuleHelper.FindSimcomModulesWindows();
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                return FindSimcomModuleHelper.FindSimcomModulesLinux();
            }

            throw new PlatformNotSupportedException("Only Windows and Linux are supported to find modems.");
        }
    }
}
