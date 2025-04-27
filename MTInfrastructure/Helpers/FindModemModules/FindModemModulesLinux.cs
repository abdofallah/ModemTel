using MTCore.Entities.Enums;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Quectel;
using MTInfrastructure.PlatformInterop;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MTInfrastructure.Helpers.FindModemModules
{
    [SupportedOSPlatform("linux")]
    public static class FindModemModulesLinux
    {
        // Constants for known Vendor/Product IDs
        private const string SIMCOM_VID = "1e0e";
        private const string SIMCOM_7600_PID = "9001";
        private const string SIMCOM_AT_INTERFACE = "02";
        private const string SIMCOM_AUDIO_INTERFACE = "04";

        private const string QUECTEL_VID = "2c7c";
        private const string QUECTEL_EG25_PID = "0125";
        private const string QUECTEL_AT_INTERFACE = "02";

        public static List<DetectedModemHardwareInfo> FindModules()
        {
            var result = new List<DetectedModemHardwareInfo>();
            var modemPortsCandidates = new Dictionary<string, Dictionary<string, string>>();

            try
            {
                using (var scanObject = new LinuxUdevScan())
                {
                    scanObject.EnumerateAddMatchSubsystem(NativeMethods.UdevSubsystemName);
                    scanObject.EnumerateScanDevices();

                    var ttyDevices = scanObject.GetLinuxDeviceInfoList();

                    foreach (var ttyDevice in ttyDevices)
                    {
                        using (ttyDevice)
                        {
                            if (!ttyDevice.DeviceIsInitialized) continue;

                            string? usbParentPath = ttyDevice.DeviceUSBParentPath;
                            if (string.IsNullOrEmpty(usbParentPath)) continue;

                            var usbParent = scanObject.GetLinuxDeviceBySysPath(usbParentPath);
                            if (usbParent == null) continue;
                            if (!usbParent.DeviceIsInitialized) continue;

                            using (usbParent)
                            {
                                // Check if this is a SIMCOM device
                                var idVendor = usbParent.GetSYAttributeValue("idVendor");
                                var idProduct = usbParent.GetSYAttributeValue("idProduct");

                                if (string.IsNullOrEmpty(idVendor) || string.IsNullOrEmpty(idProduct)) continue;

                                // Check if it's a modem we care about
                                bool isSimcom7600 = idVendor == SIMCOM_VID && idProduct == SIMCOM_7600_PID;
                                bool isQuectelEG25 = idVendor == QUECTEL_VID && idProduct == QUECTEL_EG25_PID;

                                if (!isSimcom7600 && !isQuectelEG25) continue;

                                // Get port description/type from the device metadata
                                string interfaceNumber = ttyDevice.GetPropertyValue("ID_USB_INTERFACE_NUM");
                                if (string.IsNullOrEmpty(interfaceNumber)) continue; // todo throw error?

                                // Get the tty device node path (e.g., /dev/ttyUSB0)
                                string? portPath = ttyDevice.DeviceDevnode;
                                if (string.IsNullOrEmpty(portPath)) continue;

                                // Store the port path associated with its interface for this parent device
                                if (!modemPortsCandidates.ContainsKey(usbParentPath))
                                {
                                    modemPortsCandidates[usbParentPath] = new Dictionary<string, string>();
                                }
                                modemPortsCandidates[usbParentPath][interfaceNumber] = portPath;
                            }
                        } 
                    }

                    // Process the collected candidates
                    foreach (var kvp in modemPortsCandidates)
                    {
                        string parentSysPath = kvp.Key;
                        var interfaces = kvp.Value;

                        // Re-query parent device to get VID/PID again (cleaner than passing it around)
                        string? idVendor = null;
                        string? idProduct = null;
                        using (var usbParent = scanObject.GetLinuxDeviceBySysPath(parentSysPath))
                        {
                            if (usbParent != null)
                            {
                                idVendor = usbParent.GetSYAttributeValue("idVendor");
                                idProduct = usbParent.GetSYAttributeValue("idProduct");
                            }
                        }

                        if (string.IsNullOrEmpty(idVendor) || string.IsNullOrEmpty(idProduct)) continue;

                        // Identify SIMCOM 7600
                        if (idVendor == SIMCOM_VID && idProduct == SIMCOM_7600_PID)
                        {
                            if (interfaces.TryGetValue(SIMCOM_AT_INTERFACE, out string? atPortPath) &&
                                interfaces.TryGetValue(SIMCOM_AUDIO_INTERFACE, out string? audioPortPath))
                            {
                                // Check if ports are actually available (optional but recommended)
                                if (IsPortAvailable(atPortPath) && IsPortAvailable(audioPortPath))
                                {
                                    result.Add(new DetectedModemHardwareInfo
                                    {
                                        ParentIdentifier = parentSysPath,
                                        ModemType = ModemTypeEnum.Simcom7600,
                                        AtPort = atPortPath,
                                        AudioPort = audioPortPath,
                                    });
                                }
                                else
                                {
                                    Console.WriteLine($"Simcom7600 ({parentSysPath}): AT or Audio port not available.");
                                }
                            }
                        }

                        // Identify QUECTEL EG25
                        else if (idVendor == QUECTEL_VID && idProduct == QUECTEL_EG25_PID)
                        {
                            if (interfaces.TryGetValue(QUECTEL_AT_INTERFACE, out string? atPortPath))
                            {
                                if (IsPortAvailable(atPortPath))
                                {
                                    result.Add(new DetectedModemHardwareInfo
                                    {
                                        ParentIdentifier = parentSysPath,
                                        ModemType = ModemTypeEnum.QuectelEG25,
                                        AtPort = atPortPath,
                                        UacInfo = new QuectelUacInfo
                                        {
                                            // Use parent path as identifier for ALSA lookup later
                                            // Finding exact sound card name here is complex, do it in manager init
                                            // TODO
                                            //UsbDeviceId = parentSysPath,
                                            //SoundCardNameHint = $"Quectel {QUECTEL_VID}:{QUECTEL_EG25_PID}" // Basic hint
                                        }
                                    });
                                }
                                else
                                {
                                    Console.WriteLine($"Quectel EG25 ({parentSysPath}): AT port not available.");
                                }
                            }
                        }
                    }
                }       
            }
            catch (Exception ex) {
                Console.WriteLine(ex.Message);
            }

            return result;
        }

        // Check if a port is available (not locked by another process like ModemManager)
        private static bool IsPortAvailable(string portPath)
        {
            try
            {
                // Try to open the port with non-blocking flag to test availability
                using (LinuxFileSafeHandle handle = NativeMethods.open(portPath, NativeMethods.OpenFlags.O_RDWR | NativeMethods.OpenFlags.O_NOCTTY | NativeMethods.OpenFlags.O_NONBLOCK))
                {
                    if (handle.IsInvalid)
                    {
                        var lastError = Marshal.GetLastWin32Error();
                        if (lastError == 16 /** EBUSY **/ || lastError == 13 /** EACCES **/)
                        {
                            return false;
                        }
                    }

                    handle.Close();
                }

                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Exception checking port availability: {ex.Message}");
                return false;
            }
        }

    }
}
