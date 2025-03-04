using System.Runtime.Versioning;
using Tmds.DBus;
using RJCP.IO.DeviceMgr;

namespace IqraInfrastructure.Helpers
{
    public static class FindSimcomModules
    {
        private static DeviceStatus requiredStatus = DeviceStatus.DriverLoaded | DeviceStatus.Started;

        [SupportedOSPlatform("windows")]
        public static List<(string parentPort, string AudioPort, string ATPort)> FindSimcomModulesWindows()
        {
            var result = new List<(string parentPort, string AudioPort, string ATPort)>();

            IList<DeviceInstance> deviceInstances = DeviceInstance.GetList();
            foreach (var device in deviceInstances)
            {
                if ((device.Status & requiredStatus) != requiredStatus)
                {
                    continue;
                }

                string deviceManufacturer = device.Manufacturer.ToLower();
                string deviceDescription = device.DeviceDescription.ToLower();

                if (
                    device.Class == "USB"
                    &&
                    device.HardwareIds.Any(d => d.Contains("VID_1E0E&PID_9001"))
                    &&
                    (deviceManufacturer.Contains("qualcomm") || deviceManufacturer.Contains("simtech") || deviceManufacturer.Contains("simcom"))
                    &&
                    ((deviceDescription.Contains("simcom") || deviceDescription.Contains("simtech")) && deviceDescription.Contains("9001"))
                )
                {
                    string parentPort = device.HardwareIds[0];
                    string ATPort = "";
                    string AudioPort = "";

                    foreach (var children in device.Children)
                    {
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

            return result;
        }

        // Constants for D-Bus communication
        private const string ModemManagerService = "org.freedesktop.ModemManager1";
        private const string ModemManagerPath = "/org/freedesktop/ModemManager1";
        private const string ModemInterface = "org.freedesktop.ModemManager1.Modem";

        [SupportedOSPlatform("linux")]
        public static async Task<List<(string parentPort, string AudioPort, string ATPort)>> FindSimcomModulesLinuxAsync()
        {
            var result = new List<(string parentPort, string AudioPort, string ATPort)>();

            try
            {
                var connection = Connection.System;

                // Get the ModemManager object
                    var objectManager = connection.CreateProxy<IObjectManager>(
                        ModemManagerService,
                        ModemManagerPath);

                // Get all objects managed by ModemManager
                var managedObjects = await objectManager.GetManagedObjectsAsync();

                // Filter for modem objects
                var modemObjects = managedObjects
                    .Where(x => x.Key.ToString().StartsWith("/org/freedesktop/ModemManager1/Modem/"))
                    .ToList();

                foreach (var modemObj in modemObjects)
                {
                    ObjectPath modemPath = modemObj.Key;

                    // Check if we have the Modem interface properties
                    if (!modemObj.Value.TryGetValue(ModemInterface, out IDictionary<string, object> properties))
                    {
                        continue;
                    }

                    // Get manufacturer and model
                    string? manufacturer = properties.TryGetValue("Manufacturer", out object mfgObj) ?
                        mfgObj.ToString() : string.Empty;

                    string? model = properties.TryGetValue("Model", out object modelObj) ?
                        modelObj.ToString() : string.Empty;

                    // Check if it's a SimCom modem
                    if (
                        ((manufacturer?.Contains("SIMCOM", StringComparison.OrdinalIgnoreCase) == true) || (manufacturer?.Contains("QUALCOMM", StringComparison.OrdinalIgnoreCase) == true) || (manufacturer?.Contains("SIMTECH", StringComparison.OrdinalIgnoreCase) == true))
                        &&
                        ((model?.Contains("SIMCOM", StringComparison.OrdinalIgnoreCase) == true) || (model?.Contains("SIMTECH", StringComparison.OrdinalIgnoreCase) == true))
                        &&
                        (model?.Contains("SIM7600", StringComparison.OrdinalIgnoreCase) == true)
                    )
                    {
                        // Get the modem proxy to access methods
                        var modem = connection.CreateProxy<IModem>(ModemManagerService, modemPath);

                        // Get device and ports
                        string? device = properties.TryGetValue("Device", out object deviceObj) ?
                            deviceObj.ToString() : string.Empty;

                        object? portsVariant = properties.TryGetValue("Ports", out object? portsVariantResult) ?
                            portsVariantResult : null;

                        // Process the ports data - this is an array of arrays, each inner array is [string, uint]
                        string atPort = "";
                        string audioPort = "";

                        if (portsVariant != null)
                        {
                            var portsArray = portsVariant as (string, uint)[];

                            foreach (var (portName, portType) in portsArray)
                            {
                                if (portType == 8)
                                {
                                    audioPort = $"/dev/{portName}";

                                    int atPortInt = int.Parse(portName.Replace("ttyUSB", "")) - 2;
                                    atPort = $"/dev/ttyUSB{atPortInt}";
                                }
                            }
                        }

                        // If we found at least the device and AT port, add the result
                        if (!string.IsNullOrEmpty(device) && !string.IsNullOrEmpty(atPort))
                        {
                            result.Add((device, audioPort, atPort));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error finding SimCom modules: {ex.Message}");
            }

            return result;
        }

        // Synchronous wrapper for the async method
        [SupportedOSPlatform("linux")]
        public static List<(string parentPort, string AudioPort, string ATPort)> FindSimcomModulesLinux()
        {
            return FindSimcomModulesLinuxAsync().GetAwaiter().GetResult();
        }
    }

    // D-Bus interface definitions - make these public
    [DBusInterface("org.freedesktop.DBus.ObjectManager")]
    public interface IObjectManager : IDBusObject
    {
        Task<IDictionary<ObjectPath, IDictionary<string, IDictionary<string, object>>>> GetManagedObjectsAsync();
    }
    
    [DBusInterface("org.freedesktop.ModemManager1.Modem")]
    public interface IModem : IDBusObject
    {
    }

    [DBusInterface("org.freedesktop.DBus.Properties")]
    public interface IProperties : IDBusObject
    {
        Task<object> GetAsync(string interfaceName, string propertyName);
    }
}