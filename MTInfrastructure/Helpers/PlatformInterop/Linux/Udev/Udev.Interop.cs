using System;
using System.Runtime.InteropServices;

namespace MTInfrastructure.PlatformInterop
{
    internal static partial class NativeMethods
    {
        internal const string UdevSubsystemName = "tty";

        [DllImport(Libraries.LinuxUdevLib, EntryPoint = "udev_new")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern LinuxUdevSafeHandle udev_new();

        [DllImport(Libraries.LinuxUdevLib, EntryPoint = "udev_unref")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern IntPtr udev_unref(IntPtr udevObject);

        [DllImport(Libraries.LinuxUdevLib, EntryPoint = "udev_enumerate_new")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern LinuxUdevEnumerateSafeHandle udev_enumerate_new(LinuxUdevSafeHandle udevObject);

        [DllImport(Libraries.LinuxUdevLib, EntryPoint = "udev_enumerate_unref")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern IntPtr udev_enumerate_unref(IntPtr enumerateObject);

        [DllImport(Libraries.LinuxUdevLib, BestFitMapping = false, EntryPoint = "udev_enumerate_add_match_subsystem")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern int udev_enumerate_add_match_subsystem(
            LinuxUdevEnumerateSafeHandle enumerateObject, string subsystem);

        [DllImport(Libraries.LinuxUdevLib, EntryPoint = "udev_enumerate_scan_devices")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern int udev_enumerate_scan_devices(LinuxUdevEnumerateSafeHandle enumerateObject);

        [DllImport(Libraries.LinuxUdevLib, EntryPoint = "udev_enumerate_get_list_entry")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern IntPtr udev_enumerate_get_list_entry(LinuxUdevEnumerateSafeHandle enumerateObject);

        [DllImport(Libraries.LinuxUdevLib, EntryPoint = "udev_list_entry_get_next")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern IntPtr udev_list_entry_get_next(IntPtr previousEntry);

        [DllImport(Libraries.LinuxUdevLib, EntryPoint = "udev_list_entry_get_name")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern IntPtr udev_list_entry_get_name(IntPtr currentEntry);

        [DllImport(Libraries.LinuxUdevLib, BestFitMapping = false, EntryPoint = "udev_device_new_from_syspath")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern LinuxUdevDeviceSafeHandle udev_device_new_from_syspath(
            LinuxUdevSafeHandle udevObject, string path);

        [DllImport(Libraries.LinuxUdevLib, EntryPoint = "udev_device_unref")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern IntPtr udev_device_unref(IntPtr deviceObject);

        [DllImport(Libraries.LinuxUdevLib, EntryPoint = "udev_device_get_devnode")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern IntPtr udev_device_get_devnode(LinuxUdevDeviceSafeHandle deviceObject);

        [DllImport(Libraries.LinuxUdevLib, EntryPoint = "udev_device_get_parent")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern IntPtr udev_device_get_parent(IntPtr deviceObject);
        public static IntPtr udev_device_get_parent(LinuxUdevDeviceSafeHandle deviceObject) =>
            udev_device_get_parent(deviceObject.DangerousGetHandle());

        [DllImport(Libraries.LinuxUdevLib, EntryPoint = "udev_device_get_syspath")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern IntPtr udev_device_get_syspath_internal(IntPtr deviceObject);
        public static IntPtr udev_device_get_syspath(LinuxUdevDeviceSafeHandle deviceObject) =>
            udev_device_get_syspath_internal(deviceObject.DangerousGetHandle());

        [DllImport(Libraries.LinuxUdevLib, BestFitMapping = false, EntryPoint = "udev_device_get_action")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern IntPtr udev_device_get_action(LinuxUdevDeviceSafeHandle deviceObject);

        [DllImport(Libraries.LinuxUdevLib, EntryPoint = "udev_device_get_is_initialized")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        private static extern int udev_device_get_is_initialized_internal(IntPtr udev_device);
        public static int udev_device_get_is_initialized(LinuxUdevDeviceSafeHandle udev_device) =>
             udev_device_get_is_initialized_internal(udev_device.DangerousGetHandle());

        [DllImport(Libraries.LinuxUdevLib, BestFitMapping = false, EntryPoint = "udev_device_get_sysattr_value")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        private static extern IntPtr udev_device_get_sysattr_value_internal(
            IntPtr udev_device, string sysattr);
        public static IntPtr udev_device_get_sysattr_value(
            LinuxUdevDeviceSafeHandle udev_device, string sysattr) =>
             udev_device_get_sysattr_value_internal(udev_device.DangerousGetHandle(), sysattr);

        [DllImport(Libraries.LinuxUdevLib, EntryPoint = "udev_device_get_parent_with_subsystem_devtype")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern IntPtr udev_device_get_parent_with_subsystem_devtype_internal(
           IntPtr udev_device, [MarshalAs(UnmanagedType.LPStr)] string subsystem, [MarshalAs(UnmanagedType.LPStr)] string devtype);
        public static IntPtr udev_device_get_parent_with_subsystem_devtype(
            LinuxUdevDeviceSafeHandle udevDeviceObject, string subsystem, string devtype) =>
            udev_device_get_parent_with_subsystem_devtype_internal(udevDeviceObject.DangerousGetHandle(), subsystem, devtype);

        [DllImport(Libraries.LinuxUdevLib, BestFitMapping = false, EntryPoint = "udev_device_get_property_value")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern IntPtr udev_device_get_property_value_internal(
            IntPtr udev_device, string key);
        public static IntPtr udev_device_get_property_value(
            LinuxUdevDeviceSafeHandle udev_device, string key) =>
             udev_device_get_property_value_internal(udev_device.DangerousGetHandle(), key);
    }
}
