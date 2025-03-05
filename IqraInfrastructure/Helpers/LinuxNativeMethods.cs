using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace IqraInfrastructure.Helpers
{
    [SupportedOSPlatform("linux")]
    internal static class LinuxNativeMethods
    {
        private const string LibUdev = "libudev.so.1";
        private const string LibC = "libc.so.6";

        // Constants for file operations
        public const int O_RDWR = 2;
        public const int O_NOCTTY = 256;  // 0x100
        public const int O_NONBLOCK = 2048;  // 0x800

        // Error constants
        public const int EBUSY = 16;    // Device or resource busy
        public const int EACCES = 13;   // Permission denied

        // File operations for checking port availability
        [DllImport(LibC, SetLastError = true)]
        public static extern int open([MarshalAs(UnmanagedType.LPStr)] string pathname, int flags);

        [DllImport(LibC)]
        public static extern int close(int fd);

        // Library Context
        [DllImport(LibUdev)]
        public static extern IntPtr udev_new();

        [DllImport(LibUdev)]
        public static extern IntPtr udev_unref(IntPtr udev);

        // Lists
        [DllImport(LibUdev)]
        public static extern IntPtr udev_list_entry_get_next(IntPtr list_entry);

        [DllImport(LibUdev)]
        [return: MarshalAs(UnmanagedType.LPStr)]
        public static extern string udev_list_entry_get_name(IntPtr list_entry);

        // Device
        [DllImport(LibUdev)]
        public static extern IntPtr udev_device_unref(IntPtr udev_device);

        [DllImport(LibUdev)]
        public static extern IntPtr udev_device_new_from_syspath(
            IntPtr udev,
            [MarshalAs(UnmanagedType.LPStr)] string syspath);

        [DllImport(LibUdev)]
        public static extern IntPtr udev_device_get_parent(IntPtr udev_device);

        [DllImport(LibUdev)]
        public static extern IntPtr udev_device_get_parent_with_subsystem_devtype(
            IntPtr udev_device,
            [MarshalAs(UnmanagedType.LPStr)] string subsystem,
            [MarshalAs(UnmanagedType.LPStr)] string devtype);

        [DllImport(LibUdev)]
        public static extern int udev_device_get_is_initialized(IntPtr udev_device);

        // Device Properties
        [DllImport(LibUdev)]
        public static extern IntPtr udev_device_get_devpath(IntPtr udev_device);

        [DllImport(LibUdev)]
        public static extern IntPtr udev_device_get_subsystem(IntPtr udev_device);

        [DllImport(LibUdev)]
        public static extern IntPtr udev_device_get_syspath(IntPtr udev_device);

        [DllImport(LibUdev)]
        public static extern IntPtr udev_device_get_sysname(IntPtr udev_device);

        [DllImport(LibUdev)]
        public static extern IntPtr udev_device_get_devnode(IntPtr udev_device);

        [DllImport(LibUdev)]
        public static extern IntPtr udev_device_get_property_value(
            IntPtr udev_device,
            [MarshalAs(UnmanagedType.LPStr)] string key);

        [DllImport(LibUdev)]
        public static extern IntPtr udev_device_get_driver(IntPtr udev_device);

        [DllImport(LibUdev)]
        public static extern IntPtr udev_device_get_sysattr_value(
            IntPtr udev_device,
            [MarshalAs(UnmanagedType.LPStr)] string sysattr);

        // Enumeration
        [DllImport(LibUdev)]
        public static extern IntPtr udev_enumerate_unref(IntPtr udev_enumerate);

        [DllImport(LibUdev)]
        public static extern IntPtr udev_enumerate_new(IntPtr udev);

        [DllImport(LibUdev)]
        public static extern int udev_enumerate_add_match_subsystem(
            IntPtr udev_enumerator,
            [MarshalAs(UnmanagedType.LPStr)] string value);

        [DllImport(LibUdev)]
        public static extern int udev_enumerate_scan_devices(IntPtr udev_enumerate);

        [DllImport(LibUdev)]
        public static extern IntPtr udev_enumerate_get_list_entry(IntPtr udev_enumerate);
    }
}
