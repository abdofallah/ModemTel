using System.Runtime.InteropServices;

namespace MTInfrastructure.PlatformInterop
{
    internal class LinuxUdevScan : LinuxUdev
    {
        private readonly LinuxUdevEnumerateSafeHandle _enumerateObject;
        private bool _isDisposed;

        public LinuxUdevScan()
            : base()
        {
            _enumerateObject = NativeMethods.udev_enumerate_new(_udevObject);
            _ = ThrowIfFailedNull(_enumerateObject);
        }

        public void EnumerateAddMatchSubsystem(string subsystem)
        {
            _ = ThrowIfFailedNegative(
                NativeMethods.udev_enumerate_add_match_subsystem(_enumerateObject, subsystem));
        }

        public void EnumerateScanDevices()
        {
            _ = ThrowIfFailedNegative(
                NativeMethods.udev_enumerate_scan_devices(_enumerateObject));
        }

        public IEnumerable<LinuxUdevDeviceInfo> GetLinuxDeviceInfoList()
        {
            var returnValue = new List<LinuxUdevDeviceInfo>();

            IntPtr currentEntry = NativeMethods.udev_enumerate_get_list_entry(_enumerateObject);

            while (currentEntry != IntPtr.Zero)
            {
                IntPtr namePtr = NativeMethods.udev_list_entry_get_name(currentEntry);

                LinuxUdevDeviceSafeHandle currentDevice =
                    NativeMethods.udev_device_new_from_syspath(_udevObject, Marshal.PtrToStringAnsi(namePtr));
                _ = ThrowIfFailedNull(currentDevice);

                var linuxHid = new LinuxUdevDeviceInfo(currentDevice);
                returnValue.Add(linuxHid);

                currentEntry = NativeMethods.udev_list_entry_get_next(currentEntry);
            }

            return returnValue;
        }

        public LinuxUdevDeviceInfo? GetLinuxDeviceBySysPath(string sysPath)
        {
            LinuxUdevDeviceSafeHandle device =
                NativeMethods.udev_device_new_from_syspath(_udevObject, sysPath);
            _ = ThrowIfFailedNull(device);

            return new LinuxUdevDeviceInfo(device);
        }

        protected override void Dispose(bool disposing)
        {
            if (_isDisposed)
            {
                return;
            }

            _enumerateObject.Dispose();
            base.Dispose(disposing);
            _isDisposed = true;
        }
    }
}
