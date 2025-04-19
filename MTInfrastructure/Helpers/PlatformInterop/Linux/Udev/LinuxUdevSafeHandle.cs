using System;
using System.Runtime.ConstrainedExecution;
using System.Runtime.InteropServices;

namespace MTInfrastructure.PlatformInterop
{
    // This class represents the C libudev "struct udev *" class.
    internal class LinuxUdevSafeHandle : SafeHandle
    {
        public override bool IsInvalid => handle == IntPtr.Zero;

        public LinuxUdevSafeHandle()
            : base(IntPtr.Zero, true)
        {
        }

        [ReliabilityContract(Consistency.WillNotCorruptState, Cer.MayFail)]
        override protected bool ReleaseHandle()
        {
            _ = NativeMethods.udev_unref(handle);
            return true;
        }
    }
}
