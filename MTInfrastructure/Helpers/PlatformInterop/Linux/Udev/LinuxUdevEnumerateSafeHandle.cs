using System;
using System.Runtime.ConstrainedExecution;
using System.Runtime.InteropServices;

namespace MTInfrastructure.PlatformInterop
{
    // This class represents the C libudev "struct udev_enumerate *" class.
    internal class LinuxUdevEnumerateSafeHandle : SafeHandle
    {
        public override bool IsInvalid => handle == IntPtr.Zero;

        public LinuxUdevEnumerateSafeHandle()
            : base(IntPtr.Zero, true)
        {
        }

        [ReliabilityContract(Consistency.WillNotCorruptState, Cer.MayFail)]
        override protected bool ReleaseHandle()
        {
            _ = NativeMethods.udev_enumerate_unref(handle);
            return true;
        }
    }
}
