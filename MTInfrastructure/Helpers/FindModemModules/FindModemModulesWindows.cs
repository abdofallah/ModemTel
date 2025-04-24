using MTCore.Entities.Enums;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Quectel;
using RJCP.IO.DeviceMgr;
using System.Runtime.Versioning;

namespace MTInfrastructure.Helpers.FindModemModules
{
    [SupportedOSPlatform("windows")]
    public static class FindModemModulesWindows
    {
        // Required status: Started and Driver Loaded
        private static readonly DeviceStatus RequiredStatus = DeviceStatus.DriverLoaded | DeviceStatus.Started;
        private static List<DeviceInstance> _usbHUBInstances = new List<DeviceInstance>();
        private static bool _isInitialized = false;

        // Constants for known Vendor/Product IDs
        private const string SIMCOM_VID = "1E0E";
        private const string SIMCOM_7600_PID = "9001";
        private const string QUECTEL_VID = "2C7C";
        private const string QUECTEL_EG25_PID = "0125";

        public static void Initialize()
        {
            if (_isInitialized) return;

            _usbHUBInstances = new List<DeviceInstance>();
            try
            {
                foreach (var device in DeviceInstance.GetList())
                {

                    if (device.Class != "USB" || device.Manufacturer.Contains("Standard USB HUBs")) continue;

                    device.Refresh();

                    if ((device.Status & RequiredStatus) != RequiredStatus) continue;

                    _usbHUBInstances.Add(device);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error initializing FindModemModulesWindows: {ex.Message}");
                _usbHUBInstances.Clear();
            }

            _isInitialized = true;
        }

        public static List<DetectedModemHardwareInfo> FindModules()
        {
            var result = new List<DetectedModemHardwareInfo>();
            if (!_isInitialized) return result;

            foreach (var usbHUBDevice in _usbHUBInstances)
            {
                usbHUBDevice.Refresh();
                if ((usbHUBDevice.Status & RequiredStatus) != RequiredStatus) continue;

                foreach (var usbHubChild in usbHUBDevice.Children)
                {
                    if (usbHubChild.Class != "USB") continue;

                    usbHubChild.Refresh();
                    if ((usbHubChild.Status & RequiredStatus) != RequiredStatus) continue;

                    var hardwareIds = usbHubChild.HardwareIds;
                    if (hardwareIds == null || hardwareIds.Count == 0) continue;

                    // Detect SIMCOM 7600
                    if (hardwareIds.Any(id => id.Contains($"VID_{SIMCOM_VID}", StringComparison.OrdinalIgnoreCase) &&
                                              id.Contains($"PID_{SIMCOM_7600_PID}", StringComparison.OrdinalIgnoreCase)))
                    {
                        string? atPort = null;
                        string? audioPort = null;
                        string parentId = usbHubChild.ToString();

                        foreach (var childPort in usbHubChild.Children)
                        {
                            childPort.Refresh();
                            if (childPort.Class == "Ports" && (childPort.Status & RequiredStatus) == RequiredStatus)
                            {
                                string? portName = childPort.GetDeviceProperty<string>("PortName");
                                string? description = childPort.DeviceDescription?.ToLowerInvariant();

                                if (!string.IsNullOrEmpty(portName) && !string.IsNullOrEmpty(description))
                                {
                                    // Identify AT and Audio ports based on description
                                    if (description.Contains("at port") || description.Contains("at interface"))
                                    {
                                        atPort = portName;
                                    }
                                    else if (description.Contains("audio port") || description.Contains("audio interface"))
                                    {
                                        audioPort = portName;
                                    }
                                }
                            }
                            if (atPort != null && audioPort != null) break;
                        }

                        if (!string.IsNullOrWhiteSpace(atPort) && !string.IsNullOrWhiteSpace(audioPort))
                        {
                            result.Add(new DetectedModemHardwareInfo
                            {
                                ParentIdentifier = parentId,
                                ModemType = ModemTypeEnum.Simcom7600,
                                AtPort = atPort,
                                AudioPort = audioPort
                            });
                        }
                    }

                    // Detect QUECTEL EG25
                    else if (hardwareIds.Any(id => id.Contains($"VID_{QUECTEL_VID}", StringComparison.OrdinalIgnoreCase) &&
                                                    id.Contains($"PID_{QUECTEL_EG25_PID}", StringComparison.OrdinalIgnoreCase)))
                    {
                        string? atPort = null;
                        string? audioDeviceId = null;
                        string? audioDeviceName = null;
                        string parentId = usbHubChild.ToString();

                        foreach (var childDevice in usbHubChild.Children)
                        {
                            childDevice.Refresh();
                            if ((childDevice.Status & RequiredStatus) != RequiredStatus) continue;

                            if (childDevice.Class == "Ports")
                            {
                                string? portName = childDevice.GetDeviceProperty<string>("PortName");
                                string? description = childDevice.DeviceDescription?.ToLowerInvariant();

                                // Identify AT port (adjust keywords based on actual device manager descriptions)
                                if (!string.IsNullOrEmpty(portName) && !string.IsNullOrEmpty(description) && description.Contains("at port"))
                                {
                                    atPort = portName;
                                }
                            }
                            else if (childDevice.Class == "MEDIA" || childDevice.CompatibleIds.Contains("USB\\Class_01"))
                            {
                                if (childDevice.DeviceDescription?.Contains("USB Audio", StringComparison.OrdinalIgnoreCase) ?? false)
                                {
                                    audioDeviceId = childDevice.ToString();
                                    audioDeviceName = childDevice.DeviceDescription;
                                }
                            }
                            if (atPort != null && audioDeviceId != null) break;
                        }

                        // If AT port and Audio device ID found, add to results
                        if (!string.IsNullOrWhiteSpace(atPort) && !string.IsNullOrWhiteSpace(audioDeviceId))
                        {
                            result.Add(new DetectedModemHardwareInfo
                            {
                                ParentIdentifier = parentId,
                                ModemType = ModemTypeEnum.QuectelEG25,
                                AtPort = atPort,
                                UacInfo = new QuectelUacInfo
                                {
                                    UsbDeviceId = audioDeviceId,
                                    SoundCardNameHint = audioDeviceName
                                }
                            });
                        }
                    }
                }
            }

            return result;
        }
    }
}