
using System;
using System.Runtime.InteropServices;

namespace MTInfrastructure.PlatformInterop
{
    internal static partial class NativeMethods
    {
        [Flags]
        public enum OpenFlags
        {
            O_RDONLY = 0,
            O_WRONLY = 1,
            O_RDWR = 2,
            O_NONBLOCK = 0x800,
            O_NOCTTY = 0x100
        }

        public const long HIDIOCGRAWINFO = 0x0000000080084803;
        public const long HIDIOCGRDESCSIZE = 0x0000000080044801;

        public const long HIDIOCGRDESC = 0x0000000090044802;

        public const long HIDIOCGFEATURE = 0x00000000C0004807;
        public const long HIDIOCSFEATURE = 0x00000000C0004806;
        public const int MaxFeatureBufferSize = 256;
        public const int InfoSize = 8;
        public const int DescriptorSizeSize = 4;
        public const int DescriptorSize = 4100;

        public const int OffsetInfoVendor = 4;
        public const int OffsetInfoProduct = 6;

        public const int OffsetDescSize = 0;
        public const int OffsetDescValue = 4;

        [DllImport(Libraries.LinuxKernelLib, CharSet = CharSet.Ansi, BestFitMapping = false, EntryPoint = "open",
            SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern LinuxFileSafeHandle open(string filename, OpenFlags flag);

        [DllImport(Libraries.LinuxKernelLib, CharSet = CharSet.Ansi, EntryPoint = "close", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern int close(IntPtr handle);

        [DllImport(Libraries.LinuxKernelLib, CharSet = CharSet.Ansi, EntryPoint = "ioctl", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern int ioctl(LinuxFileSafeHandle handle, long request, IntPtr result);

        // Read count bytes. Place them into outputBuffer.
        [DllImport(Libraries.LinuxKernelLib, CharSet = CharSet.Ansi, EntryPoint = "read", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern int read(LinuxFileSafeHandle handle,
                                      [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)]
                                      byte[] outputBuffer,
                                      int count);

        // Write the count bytes in inputBuffer.
        [DllImport(Libraries.LinuxKernelLib, CharSet = CharSet.Ansi, EntryPoint = "write", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern int write(int handle,
                                       [MarshalAs(UnmanagedType.LPArray)] byte[] inputBuffer,
                                       int count);

        [DllImport(Libraries.LinuxKernelLib, CharSet = CharSet.Ansi, EntryPoint = "fcntl", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern int fcntl(IntPtr fd, int cmd, int flags = 0);
    }
}
