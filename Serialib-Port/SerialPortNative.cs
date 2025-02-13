using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Serialib_Port
{
    using System.Reflection;
    using System.Runtime.InteropServices;

    public static class SerialPortNative
    {
        private const string LibraryName = "libserialib";

        static SerialPortNative()
        {
            NativeLibrary.SetDllImportResolver(typeof(SerialPortNative).Assembly, ImportResolver);
        }

        private static IntPtr ImportResolver(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
        {
            if (libraryName != LibraryName)
                return IntPtr.Zero;

            string libPath = GetLibraryPath();
            return NativeLibrary.Load(libPath);
        }

        private static string GetLibraryPath()
        {
            string fileName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? "libserialib.dll"
                : "libserialib.so";

            string rid = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? "win-x64"
                : "linux-x64";

            string libraryPath = Path.Combine(
                AppContext.BaseDirectory,
                "runtimes",
                rid,
                "native",
                fileName);

            return libraryPath;
        }

        // Native method imports
        [DllImport(LibraryName)]
        public static extern IntPtr CreateSerialLib();

        [DllImport(LibraryName)]
        public static extern void DestroySerialLib(IntPtr handle);

        [DllImport(LibraryName)]
        public static extern char OpenDevice(IntPtr handle, string device, uint bauds);

        [DllImport(LibraryName)]
        public static extern bool IsDeviceOpen(IntPtr handle);

        [DllImport(LibraryName)]
        public static extern void CloseDevice(IntPtr handle);

        [DllImport(LibraryName)]
        public static extern int WriteString(IntPtr handle, string text);

        [DllImport(LibraryName)]
        public static extern int ReadString(IntPtr handle, StringBuilder receivedString,
            char finalChar, uint maxNbBytes, uint timeOut_ms);

        [DllImport(LibraryName)]
        public static extern int WriteBytes(IntPtr handle, byte[] buffer, uint nbBytes);

        [DllImport(LibraryName)]
        public static extern int ReadBytes(IntPtr handle, byte[] buffer,
            uint maxNbBytes, uint timeOut_ms);

        [DllImport(LibraryName)]
        public static extern bool FlushReceiver(IntPtr handle);
    }
}
