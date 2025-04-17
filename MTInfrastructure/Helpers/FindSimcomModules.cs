using System.Runtime.Versioning;
using RJCP.IO.DeviceMgr;
using System.Runtime.InteropServices;

namespace MTInfrastructure.Helpers
{
    public class FindSimcomModules : IDisposable
    {  
        private bool disposedValue;

        public FindSimcomModules()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                _usbHUBInstances = new List<DeviceInstance>();
                foreach (var device in DeviceInstance.GetList().ToList())
                {
                    if (device.Class != "USB" || !device.Manufacturer.Contains("Standard USB HUBs")) continue;

                    device.Refresh();

                    if ((device.Status & requiredStatus) != requiredStatus) continue;

                    _usbHUBInstances.Add(device);
                }

                return;
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                udev = LinuxNativeMethods.udev_new();
                if (udev == IntPtr.Zero)
                {
                    throw new InvalidOperationException("Failed to initialize udev context for FindSimcomModules.");
                }

                return;
            }
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!disposedValue)
            {
                if (disposing)
                {
                    // Nothing managed specific to this class needing disposal currently.
                }

                if (udev != IntPtr.Zero)
                {
                    LinuxNativeMethods.udev_unref(udev);
                }

                disposedValue = true;
            }
        }
        ~FindSimcomModules()
        {
            Dispose(disposing: false);
        }

        public void Dispose()
        {
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }

        // WINDOWS
        private static DeviceStatus requiredStatus = DeviceStatus.DriverLoaded | DeviceStatus.Started;
        private readonly List<DeviceInstance> _usbHUBInstances;

        [SupportedOSPlatform("windows")]
        public List<(string parentPort, string AudioPort, string ATPort)> FindSimcomModulesWindows()
        {
            var result = new List<(string parentPort, string AudioPort, string ATPort)>();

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

        // LINUX
        private readonly IntPtr udev = IntPtr.Zero;

        [SupportedOSPlatform("linux")]
        public List<(string parentPort, string AudioPort, string ATPort)> FindSimcomModulesLinux()
        {
            var result = new List<(string parentPort, string AudioPort, string ATPort)>();
            if (udev == IntPtr.Zero)
            {
                return result;
            }

            IntPtr enumerate = IntPtr.Zero;
            IntPtr devices = IntPtr.Zero;

            Dictionary<string, (string parent, List<(string node, string port, string type)> ports)> modemDevices =
                new Dictionary<string, (string, List<(string, string, string)>)>();

            // Create a native memory-based implementation using libudev
            unsafe
            {
                enumerate = LinuxNativeMethods.udev_enumerate_new(udev);
                if (enumerate == IntPtr.Zero)
                {
                    return result;
                }

                // Add subsystem filters - we're interested in tty ports
                LinuxNativeMethods.udev_enumerate_add_match_subsystem(enumerate, "tty");

                LinuxNativeMethods.udev_enumerate_scan_devices(enumerate);
                devices = LinuxNativeMethods.udev_enumerate_get_list_entry(enumerate);
                if (devices == IntPtr.Zero)
                {
                    return result;
                }

                // Loop through all tty devices
                var entry = devices;
                while (entry != IntPtr.Zero)
                {
                    // Get the path of the device
                    var path = LinuxNativeMethods.udev_list_entry_get_name(entry);

                    // Get the device from the path
                    var device = LinuxNativeMethods.udev_device_new_from_syspath(udev, path);
                    if (device != IntPtr.Zero)
                    {
                        // Get device node (like /dev/ttyUSB0)
                        var devNode = Marshal.PtrToStringAnsi(LinuxNativeMethods.udev_device_get_devnode(device));
                        if (!string.IsNullOrEmpty(devNode))
                        {
                            // Get the parent device (USB device)
                            var parent = LinuxNativeMethods.udev_device_get_parent_with_subsystem_devtype(device, "usb", "usb_device");
                            if (parent != IntPtr.Zero)
                            {
                                // Check if this is a SIMCOM device
                                var idVendor = Marshal.PtrToStringAnsi(LinuxNativeMethods.udev_device_get_sysattr_value(parent, "idVendor"));
                                var idProduct = Marshal.PtrToStringAnsi(LinuxNativeMethods.udev_device_get_sysattr_value(parent, "idProduct"));

                                // Check for Simcom VID/PID: VID=1E0E, PID=9001
                                if (idVendor == "1e0e" && idProduct == "9001")
                                {
                                    var parentSysPath = Marshal.PtrToStringAnsi(LinuxNativeMethods.udev_device_get_syspath(parent));

                                    // Check if device is fully initialized
                                    var isInitialized = CheckDeviceInitialized(device);
                                    if (!isInitialized)
                                    {
                                        continue; // Skip devices that aren't fully initialized
                                    }

                                    // Get interface attributes from the device
                                    var interface_parent = LinuxNativeMethods.udev_device_get_parent(device);
                                    if (interface_parent != IntPtr.Zero)
                                    {
                                        // Try to determine the port type from the driver or properties
                                        var driver = Marshal.PtrToStringAnsi(LinuxNativeMethods.udev_device_get_driver(interface_parent));
                                        var interfaceClass = Marshal.PtrToStringAnsi(LinuxNativeMethods.udev_device_get_sysattr_value(interface_parent, "bInterfaceClass"));

                                        // Get port description/type from the device metadata
                                        var portType = DeterminePortType(device);

                                        // Extract port name from devNode (e.g., ttyUSB0 from /dev/ttyUSB0)
                                        var portName = Path.GetFileName(devNode);

                                        // Add to our dictionary of devices
                                        if (!modemDevices.ContainsKey(parentSysPath))
                                        {
                                            modemDevices[parentSysPath] = (parentSysPath, new List<(string, string, string)>());
                                        }

                                        modemDevices[parentSysPath].ports.Add((devNode, portName, portType));
                                    }
                                }
                            }
                        }
                    }

                    // Move to next device
                    entry = LinuxNativeMethods.udev_list_entry_get_next(entry);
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

                        if (port.type == "audio")
                        {
                            audioPort = $"/dev/{port.port}";
                            if (!IsPortAvailable(audioPort))
                            {
                                continue;
                            }
                        }
                        else if (port.type == "at")
                        {
                            atPort = $"/dev/{port.port}";
                            if (!IsPortAvailable(atPort))
                            {
                                continue;
                            }
                        }
                    }

                    // Add to results if we found both AT and Audio ports
                    if (!string.IsNullOrWhiteSpace(audioPort) && !string.IsNullOrWhiteSpace(atPort))
                    {
                        result.Add((parentPort, audioPort, atPort));
                    }
                }
            }

            return result;
        }

        // Check if the device is fully initialized in the system
        private bool CheckDeviceInitialized(IntPtr device)
        {
            // check using udev's is_initialized API
            var isInitializedVal = LinuxNativeMethods.udev_device_get_is_initialized(device);
            if (isInitializedVal > 0)
            {
                return true;
            }

            return false;
        }

        // Check if a port is available (not locked by another process like ModemManager)
        private bool IsPortAvailable(string portPath)
        {
            try
            {
                // Try to open the port with non-blocking flag to test availability
                var fd = LinuxNativeMethods.open(portPath, LinuxNativeMethods.O_RDWR | LinuxNativeMethods.O_NOCTTY | LinuxNativeMethods.O_NONBLOCK);
                if (fd < 0)
                {
                    // Check errno to determine if it's a permission issue or because the device is busy
                    var lastError = Marshal.GetLastWin32Error();
                    if (lastError == LinuxNativeMethods.EBUSY || lastError == LinuxNativeMethods.EACCES)
                    {
                        return false; // Port is in use or permission denied
                    }

                    // For other errors, log but consider device potentially available
                    Console.WriteLine($"Error opening port {portPath}: {lastError}");
                    return false;
                }

                // Successfully opened the port, close it and return true
                LinuxNativeMethods.close(fd);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Exception checking port availability: {ex.Message}");
                return false;
            }
        }

        // Helper method to determine port type from device properties
        private string DeterminePortType(IntPtr device)
        {
            var interfaceDescription = Marshal.PtrToStringAnsi(LinuxNativeMethods.udev_device_get_property_value(device, "ID_USB_INTERFACE_NUM"));

            // determine from interface number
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