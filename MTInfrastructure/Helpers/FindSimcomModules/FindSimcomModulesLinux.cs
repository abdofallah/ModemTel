using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MTInfrastructure.Helpers.FindSimcomModules
{
    [SupportedOSPlatform("linux")]
    public static class FindSimcomModulesLinux
    {
        private static IntPtr udev = IntPtr.Zero;
        private static bool _isInitalized = false;

        public static void Initalize()
        {
            if (_isInitalized) return;

            udev = LinuxNativeMethods.udev_new();
            if (udev == IntPtr.Zero)
            {
                throw new InvalidOperationException("Failed to initialize udev context for FindSimcomModulesLinux.");
            }

            _isInitalized = true;
        }

        public static List<(string parentPort, string AudioPort, string ATPort)> FindModules()
        {
            var result = new List<(string parentPort, string AudioPort, string ATPort)>();

            if (!_isInitalized) return result;
            if (udev == IntPtr.Zero) return result;

            IntPtr enumerate = IntPtr.Zero;
            IntPtr devices = IntPtr.Zero;

            Dictionary<string, (string parent, List<(string node, string port, string type)> ports)> modemDevices =
                new Dictionary<string, (string, List<(string, string, string)>)>();

            try
            {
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
                    // No need to check devices for Zero here, the loop condition handles it

                    // Loop through all tty devices
                    var entry = devices;
                    while (entry != IntPtr.Zero)
                    {
                        IntPtr device = IntPtr.Zero; // Initialize to Zero
                        try
                        {
                            // Get the path directly as a string
                            string? path = LinuxNativeMethods.udev_list_entry_get_name(entry);
                            if (string.IsNullOrEmpty(path))
                            {
                                Console.WriteLine("Warning: Got null or empty path from udev_list_entry_get_name."); // Log warning
                                                                                                                     // Update entry before continuing the loop
                                entry = LinuxNativeMethods.udev_list_entry_get_next(entry);
                                continue; // Skip to next entry
                            }

                            // Get the device from the path
                            device = LinuxNativeMethods.udev_device_new_from_syspath(udev, path);
                            if (device != IntPtr.Zero)
                            {
                                // Get device node (like /dev/ttyUSB0)
                                var devNodePtr = LinuxNativeMethods.udev_device_get_devnode(device);
                                // No need to Marshal if null, check first
                                if (devNodePtr != IntPtr.Zero)
                                {
                                    var devNode = Marshal.PtrToStringAnsi(devNodePtr);
                                    if (!string.IsNullOrEmpty(devNode))
                                    {
                                        // Get the parent device (USB device) - Parent references usually don't need unref
                                        var parent = LinuxNativeMethods.udev_device_get_parent_with_subsystem_devtype(device, "usb", "usb_device");
                                        if (parent != IntPtr.Zero)
                                        {
                                            // Check if this is a SIMCOM device
                                            var idVendorPtr = LinuxNativeMethods.udev_device_get_sysattr_value(parent, "idVendor");
                                            var idProductPtr = LinuxNativeMethods.udev_device_get_sysattr_value(parent, "idProduct");

                                            // Marshal only if non-null
                                            var idVendor = (idVendorPtr != IntPtr.Zero) ? Marshal.PtrToStringAnsi(idVendorPtr) : null;
                                            var idProduct = (idProductPtr != IntPtr.Zero) ? Marshal.PtrToStringAnsi(idProductPtr) : null;


                                            // Check for Simcom VID/PID: VID=1E0E, PID=9001
                                            if (idVendor == "1e0e" && idProduct == "9001")
                                            {
                                                var parentSysPathPtr = LinuxNativeMethods.udev_device_get_syspath(parent);
                                                var parentSysPath = (parentSysPathPtr != IntPtr.Zero) ? Marshal.PtrToStringAnsi(parentSysPathPtr) : null;

                                                if (string.IsNullOrEmpty(parentSysPath)) continue; // Need parent path as key

                                                // Check if device is fully initialized
                                                if (!CheckDeviceInitialized(device))
                                                {
                                                    continue; // Skip devices that aren't fully initialized
                                                }

                                                // Get interface attributes from the device
                                                var interface_parent = LinuxNativeMethods.udev_device_get_parent(device); // Parent references usually don't need unref
                                                if (interface_parent != IntPtr.Zero)
                                                {
                                                    // Get port description/type from the device metadata
                                                    var portType = DeterminePortType(device); // Assuming this doesn't allocate new udev resources

                                                    // Extract port name from devNode (e.g., ttyUSB0 from /dev/ttyUSB0)
                                                    var portName = Path.GetFileName(devNode);

                                                    // Add to our dictionary of devices
                                                    if (!modemDevices.ContainsKey(parentSysPath))
                                                    {
                                                        modemDevices[parentSysPath] = (parentSysPath, new List<(string, string, string)>());
                                                    }

                                                    if (!string.IsNullOrWhiteSpace(portName)) // Ensure portName is valid before adding
                                                    {
                                                        modemDevices[parentSysPath].ports.Add((devNode, portName, portType));
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        finally
                        {
                            if (device != IntPtr.Zero)
                            {
                                LinuxNativeMethods.udev_device_unref(device);
                            }
                        }

                        // Move to next device
                        entry = LinuxNativeMethods.udev_list_entry_get_next(entry);
                    } // End While

                    // Process the collected devices (outside the unsafe block is fine)

                } // End unsafe block
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error during Linux modem scan: {ex.Message}");
            }
            finally
            {
                // *** FIXED: Release the enumerator handle ***
                if (enumerate != IntPtr.Zero)
                {
                    LinuxNativeMethods.udev_enumerate_unref(enumerate);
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


            return result;
        }

        // Check if the device is fully initialized in the system
        private static bool CheckDeviceInitialized(IntPtr device)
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
        private static bool IsPortAvailable(string portPath)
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
        private static string DeterminePortType(IntPtr device)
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
