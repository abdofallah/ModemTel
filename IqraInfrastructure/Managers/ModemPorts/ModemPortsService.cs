using IqraCore.Entities.Modem;
using IqraCore.Entities.Modem.Log;
using IqraCore.Entities.ModemPorts;
using IqraInfrastructure.Managers.Modem;
using IqraInfrastructure.Managers.Phone;
using IqraInfrastructure.Repositories.Modem;
using Microsoft.Extensions.Logging;
using MongoDB.Driver.Linq;
using Serialib_Port;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace IqraInfrastructure.Managers.ModemPorts
{
    public class ModemPortsService
    {
        private readonly ILogger<ModemPortsService> _logger;
        private readonly ModemRepository _modemRepository;
        private readonly ModemLogsRepository _modemLogsRepository;
        private readonly SerialPortInfo _portInfo;
        private Dictionary<string, ModemPortInfo<Simcom7600Manager>> _detectedModems;
        private PhoneNumberManager _phoneNumberManager;
        private CallManager _callManager;
        private MessageManager _messageManager;

        public ModemPortsService(
            ILogger<ModemPortsService> logger,
            ModemRepository modemRepository,
            ModemLogsRepository modemLogsRepository
        )
        {
            _logger = logger;
            _modemRepository = modemRepository;
            _modemLogsRepository = modemLogsRepository;

            _portInfo = new SerialPortInfo();
            _detectedModems = new Dictionary<string, ModemPortInfo<Simcom7600Manager>>();

            // set offline status all modems when app launch
            var getAllDatabaseModems = _modemRepository.GetModems().GetAwaiter().GetResult();
            foreach (var modem in getAllDatabaseModems)
            {
                UpdateModemReadyStatus(modem.IMEI, false).GetAwaiter().GetResult();
                UpdateModemConnectedStatus(modem.IMEI, false).GetAwaiter().GetResult();
            }
        }

        public IReadOnlyDictionary<string, ModemPortInfo<Simcom7600Manager>> DetectedModems => _detectedModems;

        public void SetDependencies(PhoneNumberManager phoneNumberManager, CallManager callManager, MessageManager messageManager)
        {
            _phoneNumberManager = phoneNumberManager;
            _callManager = callManager;
            _messageManager = messageManager;
        }

        public async Task ScanForModems()
        {
            try
            {
                _portInfo.Refresh();
                var ports = _portInfo.EnumeratePorts();
                var simcomPorts = FindSimcomPorts(ports);

                var currentDetectedList = new Dictionary<string, ModemPortInfo<Simcom7600Manager>>();

                foreach (var modemPorts in simcomPorts)
                {
                    var existingModem = _detectedModems.Values
                        .FirstOrDefault(m => m.ParentPort == modemPorts.parentPort);

                    if (existingModem == null)
                    {
                        _logger.LogInformation("Modem detected at port {Port}", modemPorts.parentPort);

                        var modemInfo = await InitializeModem(modemPorts);
                        if (modemInfo == null)
                        {
                            _logger.LogInformation("Modem initialization failed at port {Port}", modemPorts.parentPort);
                            continue;
                        }

                        Stopwatch stopwatch = Stopwatch.StartNew();
                        bool hasTimedOutForIMEI = false;
                        while (true)
                        {
                            await Task.Delay(100);

                            if (stopwatch.ElapsedMilliseconds > 5000)
                            {
                                hasTimedOutForIMEI = true;
                            }

                            if (!string.IsNullOrWhiteSpace(modemInfo.ModemManager.IMEI))
                            {
                                break;
                            }
                        }

                        if (hasTimedOutForIMEI)
                        {
                            _logger.LogInformation("Modem initialized but IMEI detection timeout at port {Port}", modemPorts.parentPort);
                            continue;
                        }

                        var modemWithImeiInDatabase = await _modemRepository.GetModemByIMEI(modemInfo.IMEI);
                        if (modemWithImeiInDatabase == null)
                        {
                            await _modemRepository.InsertModem(new ModemData()
                            {
                                IMEI = modemInfo.IMEI,
                                FriendlyName = "",
                                IsEnabled = false,
                                IsReady = false,
                                LastSeenReady = DateTime.UtcNow
                            });
                        }

                        currentDetectedList.Add(modemInfo.IMEI, modemInfo);

                        RegisterModemEvents(modemInfo);

                        await modemInfo.ModemManager.LogEvent(ModemLogTypeEnum.Information, "Modem initalized and ready!");
                    }
                    else
                    {
                        if (existingModem.ModemManager.State == ModemStateEnum.Ready)
                        {
                            var previousImei = existingModem.IMEI;
                            await existingModem.ModemManager.UpdateModemInformation();

                            if (existingModem.ModemManager.IMEI != previousImei)
                            {
                                _logger.LogWarning("IMEI changed for modem at port {Port}. Reinitializing...", modemPorts.parentPort);
                                await existingModem.ModemManager.Restart();
                                continue; // skip this detected modem
                            }

                            currentDetectedList.Add(existingModem.IMEI, existingModem);
                        }
                    }
                }

                // Handle disconnected modems
                foreach (var kvp in _detectedModems)
                {
                    if (!currentDetectedList.ContainsKey(kvp.Key))
                    {
                        await kvp.Value.ModemManager.LogEvent(ModemLogTypeEnum.Information, $"Modem disconnected at port {kvp.Value.ParentPort}");
                        kvp.Value.ModemManager.Dispose();
                    }
                }

                var getAllDatabaseModems = await _modemRepository.GetModems();
                foreach (var modem in getAllDatabaseModems)
                {
                    if (currentDetectedList.ContainsKey(modem.IMEI))
                    {
                        var modemState = currentDetectedList[modem.IMEI].ModemManager.State;
                        await UpdateModemReadyStatus(modem.IMEI, modemState == ModemStateEnum.Ready);
                        await UpdateModemConnectedStatus(modem.IMEI, true);
                    }
                    else
                    {
                        await UpdateModemReadyStatus(modem.IMEI, false);
                        await UpdateModemConnectedStatus(modem.IMEI, false);
                    }
                }

                _detectedModems = currentDetectedList;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error scanning for modems");
            }
        }

        private async Task UpdateModemReadyStatus(string imei, bool isReady)
        {
            if (isReady)
            {
                await _modemRepository.UpdateModemStatusOnline(imei);
            }
            else
            {
                await _modemRepository.UpdateModemStatusOffline(imei);
            }              
        }

        private async Task UpdateModemConnectedStatus(string imei, bool isConnected)
        {
            if (isConnected)
            {
                await _modemRepository.UpdateModemStatusConnected(imei);
            }
            else
            {
                await _modemRepository.UpdateModemStatusDisconnected(imei);
            }
        }

        private async Task<ModemPortInfo<Simcom7600Manager>?> InitializeModem((string parentPort, string AudioPort, string ATPort) ports)
        {
            Simcom7600Manager modemManager = new Simcom7600Manager(_logger, _modemLogsRepository, ports.parentPort, ports.ATPort, ports.AudioPort);
            var initResult = await modemManager.Initialize();

            if (initResult)
            {
                var modemInfo = new ModemPortInfo<Simcom7600Manager>
                {
                    IMEI = modemManager.IMEI,
                    ParentPort = ports.parentPort,
                    AudioPort = ports.AudioPort,
                    ATPort = ports.ATPort,
                    ModemManager = modemManager
                };

                return modemInfo;
            }
            else
            {
                if (modemManager.IsPortOpened)
                {
                    modemManager.ClosePort();
                }
                if (modemManager.IsAudioPortOpened)
                {
                    modemManager.CloseAudioPort();
                }
                return null;
            }
        }

        private void RegisterModemEvents(ModemPortInfo<Simcom7600Manager> modem)
        {
            if (modem == null || modem.ModemManager == null)
                return;

            // Incoming call events
            modem.ModemManager.OnIncomingCall += async (sender, args) =>
            {
                _logger.LogInformation($"Incoming call from {args.PhoneNumber} to modem {modem.IMEI}");

                // Get the phone number associated with this modem
                var phoneNumber = await _phoneNumberManager.GetPhoneNumberByModemIMEI(modem.IMEI);
                if (phoneNumber == null)
                {
                    _logger.LogWarning($"Incoming call received but no phone number is associated with modem {modem.IMEI}");
                    return;
                }

                var callsessionId = await _callManager.HandleIncomingCall(modem.IMEI, args.PhoneNumber);

                await _callManager.AnswerCall(callsessionId);
            };

            // Call answered events
            modem.ModemManager.OnCallAnswered += async (sender, args) =>
            {
                _logger.LogInformation($"Call answered on modem {modem.IMEI}");
                await _callManager.HandleCallAnswered(modem.IMEI);
            };

            // Call ended events
            modem.ModemManager.OnCallEnded += async (sender, args) =>
            {
                _logger.LogInformation($"Call ended on modem {modem.IMEI}");
                await _callManager.HandleCallEnded(modem.IMEI);
            };

            // Call missed events
            modem.ModemManager.OnCallMissed += async (sender, args) =>
            {
                _logger.LogInformation($"Call missed from {args.PhoneNumber} on modem {modem.IMEI}");
                await _callManager.HandleCallMissed(modem.IMEI, args.PhoneNumber);
            };

            // Incoming message events
            modem.ModemManager.OnIncomingMessage += async (sender, args) =>
            {
                _logger.LogInformation($"Incoming message from {args.PhoneNumber} to modem {modem.IMEI}");
                await _messageManager.HandleIncomingMessage(modem.IMEI, args.PhoneNumber, args.Message);
            };
        }

        private List<(string parentPort, string AudioPort, string ATPort)> FindSimcomPorts(IReadOnlyList<PortInfo> ports)
        {
            var sortedPorts = ports
                .Where(p => IsSimcomDevice(p))
                .GroupBy(p => p.ParentPort)
                .Select(g => g.OrderBy(p => p.Port).ToList())
                .ToList(); // Materialize the collection to work with it

            List<(string parentPort, string AudioPort, string ATPort)> simcomGroups = new List<(string parentPort, string AudioPort, string ATPort)>();

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                foreach (var group in sortedPorts)
                {
                    var parentPort = group.First().ParentPort;
                    var audioPortInfo = group.FirstOrDefault(p => p.Description.Contains("Audio 9001"));
                    var atPortInfo = group.FirstOrDefault(p => p.Description.Contains("AT Port 9001"));

                    // Only add groups where both required ports are found
                    if (audioPortInfo != null && atPortInfo != null)
                    {
                        simcomGroups.Add((
                            parentPort: parentPort,
                            AudioPort: audioPortInfo.Port,
                            ATPort: atPortInfo.Port
                        ));
                    }
                }
            }
            else
            {
                throw new NotImplementedException("DRIVER LOADING NOT IMPLEMENTED CORRECTLY YET FOR LINUX!");

                // This part is unreachable due to the exception above, but keeping it for future implementation
                foreach (var group in sortedPorts)
                {
                    if (group.Count >= 4)
                    {
                        simcomGroups.Add((
                            parentPort: group.First().ParentPort,
                            AudioPort: group[3].Port,
                            ATPort: group[2].Port
                        ));
                    }
                }
            }

            return simcomGroups;
        }

        private bool IsSimcomDevice(PortInfo port)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return port.ParentDescription.Contains("Simcom USB Composite Device 9001") || port.ParentDescription.Contains("SimTech USB Composite Device 9001");
            return port.ParentManufacturer.Contains("SimTech, Incorporated");
        }
    }
}
