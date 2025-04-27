using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ConstrainedExecution;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Text;
using Microsoft.Win32; // For RegistryValueKind
using Microsoft.Win32.SafeHandles; // For SafeRegistryHandle

namespace MTInfrastructure.Helpers.PlatformInterop.Windows
{
    /// <summary>
    /// Provides P/Invoke wrappers and constants for Windows native APIs
    /// required for device management and notifications.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static class WindowsNative
    {
        internal static class User32
        {
            [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            public static extern IntPtr RegisterDeviceNotification(IntPtr hRecipient, IntPtr NotificationFilter, uint Flags);

            [DllImport("user32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool UnregisterDeviceNotification(IntPtr Handle);

            public const int WM_DEVICECHANGE = 0x0219;
            public const int DBT_DEVICEARRIVAL = 0x8000;
            public const int DBT_DEVICEREMOVECOMPLETE = 0x8004;

            [Flags]
            public enum DEVICE_NOTIFY : uint
            {
                DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000,
                DEVICE_NOTIFY_SERVICE_HANDLE = 0x00000001,
                DEVICE_NOTIFY_ALL_INTERFACE_CLASSES = 0x00000004
            }

            public enum DeviceType : uint
            {
                DBT_DEVTYP_OEM = 0x00000000,
                DBT_DEVTYP_DEVNODE = 0x00000001,
                DBT_DEVTYP_VOLUME = 0x00000002,
                DBT_DEVTYP_PORT = 0x00000003,
                DBT_DEVTYP_NET = 0x00000004,
                DBT_DEVTYP_DEVICEINTERFACE = 0x00000005,
                DBT_DEVTYP_HANDLE = 0x00000006,
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct DEV_BROADCAST_HDR
            {
                public uint dbch_size;
                public uint dbch_devicetype;
                public uint dbch_reserved;
            }

            // Note: CharSet = CharSet.Unicode is important for dbcc_name
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct DEV_BROADCAST_DEVICEINTERFACE
            {
                public uint dbcc_size;
                public uint dbcc_devicetype;
                public uint dbcc_reserved;
                public Guid dbcc_classguid;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 255)] // Adjust size if needed, check MSDN
                public string dbcc_name;
            }
        }

        internal static class Kernel32
        {
            // For SafeRegistryHandle access rights
            [Flags]
            public enum REGSAM : uint
            {
                KEY_QUERY_VALUE = 0x0001,
                KEY_SET_VALUE = 0x0002,
                KEY_CREATE_SUB_KEY = 0x0004,
                KEY_ENUMERATE_SUB_KEYS = 0x0008,
                KEY_NOTIFY = 0x0010,
                KEY_CREATE_LINK = 0x0020,
                KEY_WOW64_32KEY = 0x0200,
                KEY_WOW64_64KEY = 0x0100,
                KEY_WOW64_RES = 0x0300,
                KEY_READ = (STANDARD_RIGHTS_READ | KEY_QUERY_VALUE | KEY_ENUMERATE_SUB_KEYS | KEY_NOTIFY) & (~SYNCHRONIZE),
                KEY_WRITE = (STANDARD_RIGHTS_WRITE | KEY_SET_VALUE | KEY_CREATE_SUB_KEY) & (~SYNCHRONIZE),
                KEY_EXECUTE = KEY_READ & (~SYNCHRONIZE),
                KEY_ALL_ACCESS = (STANDARD_RIGHTS_ALL | KEY_QUERY_VALUE | KEY_SET_VALUE | KEY_CREATE_SUB_KEY | KEY_ENUMERATE_SUB_KEYS | KEY_NOTIFY | KEY_CREATE_LINK) & (~SYNCHRONIZE),

                // Specific rights
                DELETE = 0x00010000,
                READ_CONTROL = 0x00020000,
                WRITE_DAC = 0x00040000,
                WRITE_OWNER = 0x00080000,
                SYNCHRONIZE = 0x00100000,
                STANDARD_RIGHTS_REQUIRED = 0x000F0000,
                STANDARD_RIGHTS_READ = READ_CONTROL,
                STANDARD_RIGHTS_WRITE = READ_CONTROL,
                STANDARD_RIGHTS_EXECUTE = READ_CONTROL,
                STANDARD_RIGHTS_ALL = 0x001F0000,
                SPECIFIC_RIGHTS_ALL = 0x0000FFFF,
            }

            public const uint STANDARD_RIGHTS_READ = 0x00020000;
            public const uint STANDARD_RIGHTS_WRITE = 0x00020000;
            public const uint STANDARD_RIGHTS_ALL = 0x001F0000;
            public const uint SYNCHRONIZE = 0x00100000;

            // No other Kernel32 methods needed directly by the finder logic in this refactor
        }

        internal static class WinError
        {
            public const int ERROR_SUCCESS = 0;
            public const int ERROR_FILE_NOT_FOUND = 2;
            public const int ERROR_MORE_DATA = 234; // Buffer too small
            // Add other Win32 error codes if needed
        }

        internal static class AdvApi32
        {
            [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern int RegQueryValueEx(
                SafeRegistryHandle hKey,
                string lpValueName,
                int lpReserved,
                out RegistryValueKind lpType, // Use Microsoft.Win32.RegistryValueKind enum
                StringBuilder lpData, // Pointer to data buffer
                ref int lpcbData);    // Pointer to buffer size variable

            // Overload for when data might not be string (used internally by helpers sometimes)
            [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern int RegQueryValueEx(
                SafeRegistryHandle hKey,
                string lpValueName,
                int lpReserved,
                out RegistryValueKind lpType,
                IntPtr lpData, // Use IntPtr for generic buffer
                ref int lpcbData);

            [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern int RegOpenKeyEx(
                  SafeRegistryHandle hKey,
                  string subKey,
                  int ulOptions, // Typically 0
                  Kernel32.REGSAM samDesired,
                  out SafeRegistryHandle hkResult);

            // RegCloseKey is handled automatically by SafeRegistryHandle.Dispose()
        }

        [SuppressUnmanagedCodeSecurity]
        internal static class CfgMgr32
        {
            // --- SafeHandle ---
            // Wrapper for DEVINST handle
            public class SafeDevInst : SafeHandleZeroOrMinusOneIsInvalid
            {
                public SafeDevInst() : base(true) { }
                public SafeDevInst(IntPtr newHandle) : base(true) { handle = newHandle; }
                protected override bool ReleaseHandle()
                {
                    // According to MSDN and practice, DEVINST handles obtained
                    // via CM_Locate_DevNode, CM_Get_Child etc. generally do not
                    // need explicit closing. Returning true indicates success.
                    return true;
                }
            }

            // --- Enums ---
            public enum CONFIGRET : uint
            {
                CR_SUCCESS = 0x00000000, CR_DEFAULT = 0x00000001, CR_OUT_OF_MEMORY = 0x00000002, CR_INVALID_POINTER = 0x00000003,
                CR_INVALID_FLAG = 0x00000004, CR_INVALID_DEVNODE = 0x00000005, CR_INVALID_RES_DES = 0x00000006, CR_INVALID_LOG_CONF = 0x00000007,
                CR_INVALID_ARBITRATOR = 0x00000008, CR_INVALID_NODELIST = 0x00000009, CR_DEVNODE_HAS_REQS = 0x0000000A, CR_INVALID_RESOURCEID = 0x0000000B,
                CR_DLVXD_NOT_FOUND = 0x0000000C, CR_NO_SUCH_DEVNODE = 0x0000000D, CR_NO_MORE_LOG_CONF = 0x0000000E, CR_NO_MORE_RES_DES = 0x0000000F,
                CR_ALREADY_SUCH_DEVNODE = 0x00000010, CR_INVALID_RANGE_LIST = 0x00000011, CR_INVALID_RANGE = 0x00000012, CR_FAILURE = 0x00000013,
                CR_NO_SUCH_LOGICAL_DEV = 0x00000014, CR_CREATE_BLOCKED = 0x00000015, CR_NOT_SYSTEM_VM = 0x00000016, CR_REMOVE_VETOED = 0x00000017,
                CR_APM_VETOED = 0x00000018, CR_INVALID_LOAD_TYPE = 0x00000019, CR_BUFFER_SMALL = 0x0000001A, CR_NO_ARBITRATOR = 0x0000001B,
                CR_NO_REGISTRY_HANDLE = 0x0000001C, CR_REGISTRY_ERROR = 0x0000001D, CR_INVALID_DEVICE_ID = 0x0000001E, CR_INVALID_DATA = 0x0000001F,
                CR_INVALID_API = 0x00000020, CR_DEVLOADER_NOT_READY = 0x00000021, CR_NEED_RESTART = 0x00000022, CR_NO_MORE_HW_PROFILES = 0x00000023,
                CR_DEVICE_NOT_THERE = 0x00000024, CR_NO_SUCH_VALUE = 0x00000025, CR_WRONG_TYPE = 0x00000026, CR_INVALID_PRIORITY = 0x00000027,
                CR_NOT_DISABLEABLE = 0x00000028, CR_FREE_RESOURCES = 0x00000029, CR_QUERY_VETOED = 0x0000002A, CR_CANT_SHARE_IRQ = 0x0000002B,
                CR_NO_DEPENDENT = 0x0000002C, CR_SAME_RESOURCES = 0x0000002D, CR_NO_SUCH_REGISTRY_KEY = 0x0000002E, CR_INVALID_MACHINENAME = 0x0000002F,
                CR_REMOTE_COMM_FAILURE = 0x00000030, CR_MACHINE_UNAVAILABLE = 0x00000031, CR_NO_CM_SERVICES = 0x00000032, CR_ACCESS_DENIED = 0x00000033,
                CR_CALL_NOT_IMPLEMENTED = 0x00000034, CR_INVALID_PROPERTY = 0x00000035, CR_DEVICE_INTERFACE_ACTIVE = 0x00000036, CR_NO_SUCH_DEVICE_INTERFACE = 0x00000037,
                CR_INVALID_REFERENCE_STRING = 0x00000038, CR_INVALID_CONFLICT_LIST = 0x00000039, CR_INVALID_INDEX = 0x0000003A, CR_INVALID_STRUCTURE_SIZE = 0x0000003B,
                // Custom additions for helpers
                CR_UNEXPECTED_TYPE = 0x40000001,
                CR_UNEXPECTED_LENGTH = 0x40000002
            }
            public enum CM_LOCATE_DEVINST { NORMAL = 0, PHANTOM = 1, CANCELREMOVE = 2, NOVALIDATION = 4 }
            public enum CM_DRP : uint
            {
                DEVICEDESC = 0x00000001, HARDWAREID = 0x00000002, COMPATIBLEIDS = 0x00000003, UNUSED0 = 0x00000004, SERVICE = 0x00000005,
                UNUSED1 = 0x00000006, UNUSED2 = 0x00000007, CLASS = 0x00000008, CLASSGUID = 0x00000009, DRIVER = 0x0000000A, CONFIGFLAGS = 0x0000000B,
                MFG = 0x0000000C, FRIENDLYNAME = 0x0000000D, LOCATION_INFORMATION = 0x0000000E, PHYSICAL_DEVICE_OBJECT_NAME = 0x0000000F,
                CAPABILITIES = 0x00000010, UI_NUMBER = 0x00000011, UPPERFILTERS = 0x00000012, LOWERFILTERS = 0x00000013, BUSTYPEGUID = 0x00000014,
                LEGACYBUSTYPE = 0x00000015, BUSNUMBER = 0x00000016, ENUMERATOR_NAME = 0x00000017, SECURITY = 0x00000018, SECURITY_SDS = 0x00000019,
                DEVTYPE = 0x0000001A, EXCLUSIVE = 0x0000001B, CHARACTERISTICS = 0x0000001C, ADDRESS = 0x0000001D, UI_NUMBER_DESC_FORMAT = 0x0000001E,
                DEVICE_POWER_DATA = 0x0000001F, REMOVAL_POLICY = 0x00000020, REMOVAL_POLICY_HW_DEFAULT = 0x00000021, REMOVAL_POLICY_OVERRIDE = 0x00000022,
                INSTALL_STATE = 0x00000023, LOCATION_PATHS = 0x00000024, BASE_CONTAINERID = 0x00000025
            }
            [Flags]
            public enum DN_STATUS : uint
            {
                ROOT_ENUMERATED = 0x00000001, DRIVER_LOADED = 0x00000002, ENUM_LOADED = 0x00000004, STARTED = 0x00000008, MANUAL = 0x00000010,
                NEED_TO_ENUM = 0x00000020, NOT_FIRST_TIME = 0x00000040, HARDWARE_ENUM = 0x00000080, LIAR = 0x00000100, HAS_MARK = 0x00000200,
                HAS_PROBLEM = 0x00000400, FILTERED = 0x00000800, MOVED = 0x00001000, DISABLEABLE = 0x00002000, REMOVABLE = 0x00004000,
                PRIVATE_PROBLEM = 0x00008000, MF_PARENT = 0x00010000, MF_CHILD = 0x00020000, WILL_BE_REMOVED = 0x00040000,
                // Add other status flags if needed for more detailed checks
                // NEED_RESTART = LIAR (Alias)
            }
            public enum RegDisposition { OpenAlways = 0, OpenExisting = 1 }
            [Flags] public enum CM_OPEN_DEVNODE_KEY_FLAG : uint { CM_OPEN_DEVNODE_KEY_DEVICE = 1, /* Other flags exist */ }

            // --- P/Invokes ---
            [DllImport("cfgmgr32.dll", SetLastError = false, CharSet = CharSet.Unicode, ExactSpelling = true, EntryPoint = "CM_Locate_DevNodeW")]
            public static extern CONFIGRET CM_Locate_DevNode(out SafeDevInst devInst, string devInstId, CM_LOCATE_DEVINST flags);

            [DllImport("cfgmgr32.dll", SetLastError = false, ExactSpelling = true)]
            public static extern CONFIGRET CM_Get_Child(out SafeDevInst childDevInst, SafeDevInst devInst, int flags); // flags typically 0

            [DllImport("cfgmgr32.dll", SetLastError = false, ExactSpelling = true)]
            public static extern CONFIGRET CM_Get_Sibling(out SafeDevInst siblingDevInst, SafeDevInst devInst, int flags); // flags typically 0

            [DllImport("cfgmgr32.dll", SetLastError = false, ExactSpelling = true)]
            public static extern CONFIGRET CM_Get_DevNode_Status(out DN_STATUS status, out int problem, SafeDevInst devInst, int flags); // flags typically 0

            [DllImport("cfgmgr32.dll", SetLastError = false, CharSet = CharSet.Unicode, ExactSpelling = true, EntryPoint = "CM_Get_Device_IDW")]
            private static extern CONFIGRET CM_Get_Device_ID_Internal(SafeDevInst devInst, StringBuilder buffer, int bufferLen, int flags); // flags typically 0

            // Helper for CM_Get_Device_ID
            public static CONFIGRET CM_Get_Device_ID(SafeDevInst devInst, out string instanceId)
            {
                // MAX_DEVICE_ID_LEN is 200, using 256 for safety.
                StringBuilder buffer = new StringBuilder(256);
                CONFIGRET ret = CM_Get_Device_ID_Internal(devInst, buffer, buffer.Capacity, 0);
                instanceId = (ret == CONFIGRET.CR_SUCCESS) ? buffer.ToString() : null;
                return ret;
            }

            // Base P/Invoke for getting registry property
            // Note: dataType mapped to RegistryValueKind for convenience
            [DllImport("cfgmgr32.dll", SetLastError = false, CharSet = CharSet.Unicode, ExactSpelling = true, EntryPoint = "CM_Get_DevNode_Registry_PropertyW")]
            private static extern CONFIGRET CM_Get_DevNode_Registry_Property_Buffer(SafeDevInst devInst, CM_DRP property, out RegistryValueKind dataType, IntPtr buffer, ref int bufferLen, int flags); // flags typically 0

            // Overload for StringBuilder (used for REG_SZ)
            [DllImport("cfgmgr32.dll", SetLastError = false, CharSet = CharSet.Unicode, ExactSpelling = true, EntryPoint = "CM_Get_DevNode_Registry_PropertyW")]
            private static extern CONFIGRET CM_Get_DevNode_Registry_Property_StringBuilder(SafeDevInst devInst, CM_DRP property, out RegistryValueKind dataType, StringBuilder buffer, ref int bufferLen, int flags); // flags typically 0

            // Helper for getting string properties (REG_SZ)
            public static CONFIGRET CM_Get_DevNode_Registry_Property(SafeDevInst devInst, CM_DRP property, out RegistryValueKind dataType, out string value)
            {
                int length = 0;
                dataType = RegistryValueKind.Unknown;
                // First call to get the required buffer size (length)
                CONFIGRET ret = CM_Get_DevNode_Registry_Property_Buffer(devInst, property, out dataType, IntPtr.Zero, ref length, 0);

                // Expect CR_BUFFER_SMALL if property exists, or CR_SUCCESS if zero length.
                // If CR_NO_SUCH_VALUE or other error, return immediately.
                if (ret != CONFIGRET.CR_BUFFER_SMALL && ret != CONFIGRET.CR_SUCCESS)
                {
                    value = null;
                    return ret == CONFIGRET.CR_SUCCESS ? CONFIGRET.CR_NO_SUCH_VALUE : ret; // Normalize CR_SUCCESS on zero length to NO_SUCH_VALUE conceptually
                }
                if (length <= 0) // Should not happen with CR_BUFFER_SMALL, but check anyway
                {
                    value = string.Empty; // Or null? Empty seems more appropriate for zero length property
                    return CONFIGRET.CR_SUCCESS; // Technically success, but empty
                }
                if (dataType != RegistryValueKind.String)
                {
                    value = null;
                    return CONFIGRET.CR_WRONG_TYPE;
                }

                // Allocate buffer and make the second call
                // Length is in bytes, need char count for StringBuilder capacity. +1 for safety.
                int charCount = (length / sizeof(char));
                StringBuilder sb = new StringBuilder(charCount);
                ret = CM_Get_DevNode_Registry_Property_StringBuilder(devInst, property, out _, sb, ref length, 0);

                value = (ret == CONFIGRET.CR_SUCCESS) ? sb.ToString() : null;
                return ret;
            }

            // Helper for getting multi-string properties (REG_MULTI_SZ)
            public static CONFIGRET CM_Get_DevNode_Registry_Property(SafeDevInst devInst, CM_DRP property, out RegistryValueKind dataType, out string[] value)
            {
                int length = 0;
                dataType = RegistryValueKind.Unknown;
                // First call to get the required buffer size
                CONFIGRET ret = CM_Get_DevNode_Registry_Property_Buffer(devInst, property, out dataType, IntPtr.Zero, ref length, 0);

                if (ret != CONFIGRET.CR_BUFFER_SMALL && ret != CONFIGRET.CR_SUCCESS)
                {
                    value = null;
                    return ret == CONFIGRET.CR_SUCCESS ? CONFIGRET.CR_NO_SUCH_VALUE : ret;
                }
                if (length <= 0)
                {
                    value = Array.Empty<string>();
                    return CONFIGRET.CR_SUCCESS;
                }
                if (dataType != RegistryValueKind.MultiString)
                {
                    value = null;
                    return CONFIGRET.CR_WRONG_TYPE;
                }

                // Allocate buffer and make the second call
                IntPtr buffer = Marshal.AllocHGlobal(length);
                try
                {
                    ret = CM_Get_DevNode_Registry_Property_Buffer(devInst, property, out _, buffer, ref length, 0);
                    if (ret != CONFIGRET.CR_SUCCESS)
                    {
                        value = null;
                        return ret;
                    }

                    // Marshal the multi-sz buffer into a string array
                    List<string> strings = new List<string>();
                    IntPtr current = buffer;
                    while (true)
                    {
                        // Read unicode string from pointer
                        string s = Marshal.PtrToStringUni(current);
                        // An empty string indicates the double null termination
                        if (string.IsNullOrEmpty(s)) break;
                        strings.Add(s);
                        // Move pointer past the string and its null terminator (char size is 2 bytes)
                        current = IntPtr.Add(current, (s.Length + 1) * sizeof(char));
                    }
                    value = strings.ToArray();
                    return CONFIGRET.CR_SUCCESS;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct PROPERTYKEY
            {
                public Guid fmtid;
                public uint pid;

                public PROPERTYKEY(Guid fmtid, uint pid)
                {
                    this.fmtid = fmtid;
                    this.pid = pid;
                }
            }
            [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern CONFIGRET CM_Get_DevNode_PropertyW(
               SafeDevInst dnDevInst,
               ref PROPERTYKEY PropertyKey,
               out uint PropertyType,
               out Guid PropertyBuffer,          // StringBuilder for single string
               ref uint PropertyBufferSize,
               uint ulFlags = 0);
            public static readonly PROPERTYKEY DEVPKEY_Device_ContainerId = new PROPERTYKEY(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
            public static CONFIGRET CM_Get_DevNode_ContainerId(SafeDevInst devInst, out Guid containerId)
            {
                containerId = Guid.Empty;
                uint bufferSize = (uint)Marshal.SizeOf(typeof(Guid));
                PROPERTYKEY pkey = DEVPKEY_Device_ContainerId; // Use the defined PKEY
                uint propType;

                CONFIGRET ret = CM_Get_DevNode_PropertyW(devInst, ref pkey, out propType, out containerId, ref bufferSize);
                if (ret == CONFIGRET.CR_SUCCESS && propType == 13 /*DEVPROP_TYPE_GUID*/) // 13 is DEVPROP_TYPE_GUID
                {
                    return CONFIGRET.CR_SUCCESS;
                }
                // Reset guid if failed or wrong type
                containerId = Guid.Empty;
                return ret == CONFIGRET.CR_SUCCESS ? CONFIGRET.CR_INVALID_PROPERTY : ret; // Return invalid property if type mismatch
            }

            [DllImport("cfgmgr32.dll", SetLastError = false, CharSet = CharSet.Unicode, ExactSpelling = true, EntryPoint = "CM_Open_DevNode_Key")]
            public static extern CONFIGRET CM_Open_DevNode_Key(SafeDevInst devInst, Kernel32.REGSAM samDesired, int hardwareProfile, RegDisposition disposition, out SafeRegistryHandle phkDevice, CM_OPEN_DEVNODE_KEY_FLAG ulFlags);

            [DllImport("cfgmgr32.dll", SetLastError = false, CharSet = CharSet.Unicode, ExactSpelling = true, EntryPoint = "CM_Get_Device_ID_List_SizeW")]
            private static extern CONFIGRET CM_Get_Device_ID_List_Size(out int length, string filter, int flags); // flags = 0 for present devices

            [DllImport("cfgmgr32.dll", SetLastError = false, CharSet = CharSet.Unicode, ExactSpelling = true, EntryPoint = "CM_Get_Device_ID_ListW")]
            private static extern CONFIGRET CM_Get_Device_ID_List_Internal(string filter, IntPtr buffer, int length, int flags); // flags typically 0

            // Helper for CM_Get_Device_ID_List
            public static CONFIGRET CM_Get_Device_ID_List(string filter, out List<string> deviceIds)
            {
                deviceIds = new List<string>();
                // Get required size. Use flag 0 for currently present devices.
                CONFIGRET ret = CM_Get_Device_ID_List_Size(out int length, filter, 0);
                if (ret != CONFIGRET.CR_SUCCESS)
                {
                    // If CR_SUCCESS and length is 0 or 1 (only double null), it means no devices match.
                    // Treat this as success but return empty list.
                    return (ret == CONFIGRET.CR_SUCCESS && length <= 1) ? CONFIGRET.CR_SUCCESS : ret;
                }
                if (length <= 1) // Only contains the terminating double null
                {
                    return CONFIGRET.CR_SUCCESS; // No devices found is not an error here
                }

                // Allocate buffer (length is in characters, need bytes)
                IntPtr buffer = Marshal.AllocHGlobal(length * sizeof(char));
                try
                {
                    ret = CM_Get_Device_ID_List_Internal(filter, buffer, length, 0);
                    if (ret != CONFIGRET.CR_SUCCESS)
                    {
                        return ret;
                    }

                    // Marshal multi-sz string list
                    IntPtr current = buffer;
                    while (true)
                    {
                        string s = Marshal.PtrToStringUni(current);
                        if (string.IsNullOrEmpty(s)) break; // End of list (double null)
                        deviceIds.Add(s);
                        current = IntPtr.Add(current, (s.Length + 1) * sizeof(char));
                    }
                    return CONFIGRET.CR_SUCCESS;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }

            // --- Structures and Enums for CM_Register_Notification ---

            public enum CM_NOTIFY_FILTER_TYPE : uint
            {
                CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE = 0x00000000,
                CM_NOTIFY_FILTER_TYPE_DEVICEHANDLE = 0x00000001,
                CM_NOTIFY_FILTER_TYPE_DEVICEINSTANCE = 0x00000002
                // There might be more flags depending on Windows version
            }

            [Flags]
            public enum CM_NOTIFY_FILTER_FLAG : uint // Renamed from Flags for clarity if needed, use DWORD (uint)
            {
                NONE = 0, // Added for clarity
                CM_NOTIFY_FILTER_FLAG_ALL_INTERFACE_CLASSES = 0x00000001,
                CM_NOTIFY_FILTER_FLAG_ALL_DEVICE_INSTANCES = 0x00000002
            }

            // Use Guid instead of byte[16] for easier handling in C#
            [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode)]
            public unsafe struct CM_NOTIFY_FILTER
            {
                public const int MAX_DEVICE_ID_LEN = 200; // From cfgmgr32.h documentation

                [FieldOffset(0)]
                public uint cbSize; // DWORD
                [FieldOffset(4)]
                public CM_NOTIFY_FILTER_FLAG Flags; // DWORD - Use the enum directly
                [FieldOffset(8)]
                public CM_NOTIFY_FILTER_TYPE FilterType; // CM_NOTIFY_FILTER_TYPE (enum)
                [FieldOffset(12)]
                public uint Reserved; // DWORD

                // --- Union starts here (Offset 16) ---
                // All members of the union share the same memory location, starting at offset 16.

                [FieldOffset(16)]
                public Guid ClassGuid; // For DeviceInterface filter type

                [FieldOffset(16)]
                public IntPtr hTarget; // For DeviceHandle filter type (HANDLE is IntPtr in C#)

                [FieldOffset(16)]
                public fixed char InstanceId[MAX_DEVICE_ID_LEN]; // For DeviceInstance filter type
                                                                 // fixed buffers require the struct/method to be marked 'unsafe'
            }

            // Define callback delegate signature
            // Return value should be DWORD (uint) according to docs - typically ERROR_SUCCESS (0)
            public delegate uint PCM_NOTIFY_CALLBACK(
                IntPtr hNotify,
                IntPtr context, // User-defined context pointer
                CM_NOTIFY_ACTION action,
                IntPtr eventData, // Pointer to CM_NOTIFY_EVENT_DATA
                uint eventDataSize);

            // Notification handle wrapper
            public class SafeCmNotificationHandle : SafeHandleZeroOrMinusOneIsInvalid
            {
                public SafeCmNotificationHandle() : base(true) { }

                // Define the constructor required for P/Invoke to automatically marshal handle
                internal SafeCmNotificationHandle(IntPtr preexistingHandle, bool ownsHandle) : base(ownsHandle)
                {
                    SetHandle(preexistingHandle);
                }

                [ReliabilityContract(Consistency.WillNotCorruptState, Cer.Success)]
                protected override bool ReleaseHandle()
                {
                    // Call CM_Unregister_Notification to release the handle
                    return CM_Unregister_Notification(handle) == CONFIGRET.CR_SUCCESS;
                }
            }

            public enum CM_NOTIFY_ACTION : uint
            {
                // Define actions based on documentation for the specific filter type
                // Example for Device Interface:
                CM_NOTIFY_ACTION_DEVICEINTERFACEARRIVAL = 0x00000000,
                CM_NOTIFY_ACTION_DEVICEINTERFACEREMOVAL = 0x00000001,
                // ... other actions like QueryRemove, QueryRemoveFailed, etc.
                // Actions for other filter types (Instance, Handle) will have different values
            }

            // Structure passed to the callback in eventData pointer
            // Adjust fields based on documentation for used FilterType
            // This is a simplified example for Device Interface
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct CM_NOTIFY_EVENT_DATA
            {
                public CM_NOTIFY_FILTER_TYPE FilterType;
                public uint Reserved;
                // This should represent the union in the actual C struct
                // For CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE, it contains the SymbolicLink
                // Use IntPtr or specific layout if known. For simplicity, we might Marshal manually.
                // A common field is the SymbolicLink name:
                // Using private fields and public properties with manual marshalling might be safer
                // if the exact structure layout including potential union padding is uncertain.
                // For now, assume direct access works (needs testing):
                public Guid ClassGuid; // Matches filter
                [MarshalAs(UnmanagedType.LPWStr)] // Pointer to wide string
                public string SymbolicLink;
            }


            // --- P/Invokes for CM_Register_Notification ---

            [DllImport("CfgMgr32.dll", SetLastError = true)]
            public static extern CONFIGRET CM_Register_Notification(
                ref CM_NOTIFY_FILTER pFilter, // Pass struct by reference
                IntPtr pContext,
                PCM_NOTIFY_CALLBACK pCallback,
                out SafeCmNotificationHandle pNotifyContext);

            [DllImport("CfgMgr32.dll", SetLastError = true)]
            public static extern CONFIGRET CM_Unregister_Notification(IntPtr hNotify); // Takes raw handle
        }
    }
}