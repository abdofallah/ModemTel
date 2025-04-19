using System;
using System.Runtime.ConstrainedExecution;
using System.Runtime.InteropServices;

namespace MTInfrastructure.PlatformInterop
{
    // This class represents the C libudev "struct udev_device *" class.
    internal class LinuxUdevDeviceSafeHandle : SafeHandle
    {
        public override bool IsInvalid => handle == IntPtr.Zero;

        public LinuxUdevDeviceSafeHandle()
            : base(IntPtr.Zero, true)
        {
        }

        [ReliabilityContract(Consistency.WillNotCorruptState, Cer.MayFail)]
        override protected bool ReleaseHandle()
        {
            _ = NativeMethods.udev_device_unref(handle);
            return true;
        }
    }
}
