using RJCP.IO.DeviceMgr;
using System.Runtime.Versioning;

namespace MTInfrastructure.Helpers.FindSimcomModules
{
    [SupportedOSPlatform("windows")]
    public static class FindSimcomModulesWindows
    {
        private static DeviceStatus requiredStatus = DeviceStatus.DriverLoaded | DeviceStatus.Started;
        private static List<DeviceInstance> _usbHUBInstances;
        private static bool _isInitalized = false;

        public static void Initalize()
        {
            if (_isInitalized) return;

            _usbHUBInstances = new List<DeviceInstance>();
            foreach (var device in DeviceInstance.GetList().ToList())
            {
                if (device.Class != "USB" || !device.Manufacturer.Contains("Standard USB HUBs")) continue;

                device.Refresh();

                if ((device.Status & requiredStatus) != requiredStatus) continue;

                _usbHUBInstances.Add(device);
            }

            _isInitalized = true;
        }

        public static List<(string parentPort, string AudioPort, string ATPort)> FindModules()
        {
            var result = new List<(string parentPort, string AudioPort, string ATPort)>();

            if (!_isInitalized) return result;

            foreach (var usbHUBDevice in _usbHUBInstances)
            {
                usbHUBDevice.Refresh();
                if ((usbHUBDevice.Status & requiredStatus) != requiredStatus) continue;

                foreach (var usbHubChild in usbHUBDevice.Children)
                {
                    if (usbHubChild.Class != "USB") continue;

                    usbHubChild.Refresh();
                    if ((usbHubChild.Status & requiredStatus) != requiredStatus) continue;

                    string deviceManufacturer = usbHubChild.Manufacturer.ToLower();
                    string deviceDescription = usbHubChild.DeviceDescription.ToLower();

                    if (
                        usbHubChild.HardwareIds.Any(d => d.Contains("VID_1E0E&PID_9001"))
                        &&
                        (deviceManufacturer.Contains("qualcomm") || deviceManufacturer.Contains("simtech") || deviceManufacturer.Contains("simcom"))
                        &&
                        ((deviceDescription.Contains("simcom") || deviceDescription.Contains("simtech")) && deviceDescription.Contains("9001"))
                    )
                    {
                        string parentPort = usbHubChild.HardwareIds[0];
                        string ATPort = "";
                        string AudioPort = "";

                        foreach (var children in usbHubChild.Children)
                        {
                            children.Refresh();

                            if (children.Class == "Ports")
                            {
                                string? portName = children.GetDeviceProperty<string?>("PortName");
                                if (string.IsNullOrEmpty(portName))
                                {
                                    continue;
                                }

                                string childrenDescription = children.DeviceDescription.ToLower();

                                if (childrenDescription.Contains("at port 9001") || childrenDescription.Contains("at 9001"))
                                {
                                    ATPort = portName;
                                    continue;
                                }

                                if (childrenDescription.Contains("audio port 9001") || childrenDescription.Contains("audio 9001"))
                                {
                                    AudioPort = portName;
                                    continue;
                                }
                            }
                        }

                        if (string.IsNullOrWhiteSpace(AudioPort) || string.IsNullOrWhiteSpace(ATPort))
                        {
                            continue;
                        }

                        result.Add((parentPort, AudioPort, ATPort));
                    }
                }


            }

            return result;
        }

    }
}
