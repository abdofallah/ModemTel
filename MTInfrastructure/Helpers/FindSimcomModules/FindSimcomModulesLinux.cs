using MTInfrastructure.PlatformInterop;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MTInfrastructure.Helpers.FindSimcomModules
{
    [SupportedOSPlatform("linux")]
    public static class FindSimcomModulesLinux
    {
        public static List<(string parentPort, string AudioPort, string ATPort)> FindModules()
        {
            var result = new List<(string parentPort, string AudioPort, string ATPort)>();

            try
            {
                Dictionary<string, (string parent, List<(string node, string port, string type)> ports)> modemDevices =
               new Dictionary<string, (string, List<(string, string, string)>)>();

                using (var scanObject = new LinuxUdevScan())
                {
                    scanObject.EnumerateAddMatchSubsystem(NativeMethods.UdevSubsystemName);
                    scanObject.EnumerateScanDevices();

                    var devicesList = scanObject.GetLinuxDeviceInfoList();

                    foreach (var device in devicesList)
                    {
                        using (device)
                        {
                            // Check if has parent of type usb/usb_device
                            if (string.IsNullOrEmpty(device.DeviceParentPath) || string.IsNullOrEmpty(device.DeviceUSBParentPath) || device.DeviceIsInitialized == false) continue;

                            // Get Main USB composite parent
                            var usbParent = scanObject.GetLinuxDeviceBySysPath(device.DeviceUSBParentPath);
                            if (usbParent == null) continue;

                            using (usbParent)
                            {
                                // Check if this is a SIMCOM device
                                var idVendor = usbParent.GetSYAttributeValue("idVendor");
                                var idProduct = usbParent.GetSYAttributeValue("idProduct");

                                if (string.IsNullOrEmpty(idVendor) || string.IsNullOrEmpty(idProduct)) continue;
                                if (idVendor != "1e0e" || idProduct != "9001") continue;

                                // now we know its a simcom 7600 and is running so any error should matter

                                // Get port description/type from the device metadata
                                string deviceUSBInterfaceNumber = device.GetPropertyValue("ID_USB_INTERFACE_NUM");
                                if (string.IsNullOrEmpty(deviceUSBInterfaceNumber)) continue; // todo throw error?

                                var portType = DeterminePortType(deviceUSBInterfaceNumber);
                            
                                // Extract port name from devNode (e.g., ttyUSB0 from /dev/ttyUSB0)
                                var portName = Path.GetFileName(device.DeviceDevnode);
                                if (!modemDevices.ContainsKey(usbParent.DevicePath))
                                {
                                    modemDevices[usbParent.DevicePath] = (usbParent.DevicePath, new List<(string, string, string)>());
                                }
                                if (!string.IsNullOrWhiteSpace(portName)) // Ensure portName is valid before adding
                                {
                                    modemDevices[usbParent.DevicePath].ports.Add((device.DeviceDevnode, portName, portType));
                                }
                            }
                        } 
                    }
                }

                // Process the collected devices
                foreach (var device in modemDevices.Values)
                {
                    string parentPort = device.parent;
                    string audioPort = string.Empty;
                    string atPort = string.Empty;

                    foreach (var port in device.ports)
                    {
                        if (string.IsNullOrWhiteSpace(port.port) || port.type == "unknown") continue;

                        // Use the full device node path from the collected data
                        var fullPortPath = port.node; // e.g., /dev/ttyUSB0

                        if (port.type == "audio")
                        {
                            if (IsPortAvailable(fullPortPath)) // Check availability *before* assigning
                            {
                                audioPort = fullPortPath;
                            }
                        }
                        else if (port.type == "at")
                        {
                            if (IsPortAvailable(fullPortPath)) // Check availability *before* assigning
                            {
                                atPort = fullPortPath;
                            }
                        }
                    }

                    // Add to results if we found both *available* AT and Audio ports
                    if (!string.IsNullOrWhiteSpace(audioPort) && !string.IsNullOrWhiteSpace(atPort))
                    {
                        result.Add((parentPort, audioPort, atPort));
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

        // Helper method to determine port type from device properties
        private static string DeterminePortType(string interfaceDescription)
        {
            if (!string.IsNullOrEmpty(interfaceDescription))
            {
                // Based on common Simcom7600g configuration:
                if (interfaceDescription == "02")
                    return "at";
                if (interfaceDescription == "04")
                    return "audio";
            }

            return "unknown";
        }

    }
}
