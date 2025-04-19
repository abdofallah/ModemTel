using System;
using System.Runtime.ConstrainedExecution;
using System.Runtime.InteropServices;

namespace MTInfrastructure.PlatformInterop
{
    // This class represents the libc file descriptor, the return from a call to
    // open.
    internal class LinuxFileSafeHandle : SafeHandle
    {
        private const long InvalidHandle = 0x00000000FFFFFFFF;

        public override bool IsInvalid => handle.ToInt64() == InvalidHandle;

        public LinuxFileSafeHandle()
            : base(new IntPtr(0x00000000FFFFFFFF), true)
        {
        }

        [ReliabilityContract(Consistency.WillNotCorruptState, Cer.MayFail)]
        override protected bool ReleaseHandle() => NativeMethods.close(handle) == 0;
    }
}
