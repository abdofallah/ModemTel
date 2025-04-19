using NAudio.CoreAudioApi;
using System.Runtime.InteropServices;

namespace MTInfrastructure.PlatformInterop
{
    internal class LinuxUdevDeviceInfo : IDisposable
    {
        public readonly LinuxUdevDeviceSafeHandle DeviceHandler;

        public readonly string DevicePath;
        public readonly string DeviceDevnode;
        public readonly string? DeviceParentPath;
        public readonly string? DeviceUSBParentPath;
        public readonly bool DeviceIsInitialized;

        public LinuxUdevDeviceInfo(LinuxUdevDeviceSafeHandle deviceHandle)
        {
            DeviceHandler = deviceHandle;

            DevicePath = DeviceGetPath();
            DeviceDevnode = DeviceGetDevnode();
            DeviceParentPath = DeviceGetParentPath();
            DeviceUSBParentPath = DeviceGetUSBParentPath();
            DeviceIsInitialized = CheckDeviceInitialized();
        }
 
        // Private General Information
        private string DeviceGetPath()
        {
            IntPtr pathPtr = NativeMethods.udev_device_get_syspath(DeviceHandler);
            if (pathPtr == IntPtr.Zero) return string.Empty;
            return Marshal.PtrToStringAnsi(pathPtr);
        }
        private string DeviceGetDevnode()
        {
            IntPtr devnodePtr = NativeMethods.udev_device_get_devnode(DeviceHandler);
            if (devnodePtr == IntPtr.Zero) return string.Empty;
            return Marshal.PtrToStringAnsi(devnodePtr);
        }
        private string? DeviceGetParentPath()
        {
            IntPtr parentPathPtr = NativeMethods.udev_device_get_parent(DeviceHandler);
            if (parentPathPtr == IntPtr.Zero) return null;
            return DeviceGetPathByPointer(parentPathPtr);
        }
        private string? DeviceGetUSBParentPath()
        {
            IntPtr parentPathPtr = NativeMethods.udev_device_get_parent_with_subsystem_devtype(DeviceHandler, "usb", "usb_device");
            if (parentPathPtr == IntPtr.Zero) return null;
            return DeviceGetPathByPointer(parentPathPtr);
        }
        private bool CheckDeviceInitialized()
        {
            // check using udev's is_initialized API
            var isInitializedVal = NativeMethods.udev_device_get_is_initialized(DeviceHandler);
            if (isInitializedVal > 0)
            {
                return true;
            }

            return false;
        }

        // Public Helpers
        public string GetSYAttributeValue(string attribute)
        {
            IntPtr valuePtr = NativeMethods.udev_device_get_sysattr_value(DeviceHandler, attribute);
            if (valuePtr == IntPtr.Zero) return string.Empty;
            return Marshal.PtrToStringAnsi(valuePtr);
        }
        public string GetPropertyValue(string property)
        {
            IntPtr valuePtr = NativeMethods.udev_device_get_property_value(DeviceHandler, property);
            if (valuePtr == IntPtr.Zero) return string.Empty;
            return Marshal.PtrToStringAnsi(valuePtr);
        }

        public void Dispose()
        {
            DeviceHandler.Dispose();
        }

        // Static Helpers
        public static string DeviceGetPathByPointer(IntPtr udevDevice)
        {
            IntPtr pathPtr = NativeMethods.udev_device_get_syspath_internal(udevDevice);
            if (pathPtr == IntPtr.Zero) return string.Empty;
            return Marshal.PtrToStringAnsi(pathPtr);
        }
    }
}
