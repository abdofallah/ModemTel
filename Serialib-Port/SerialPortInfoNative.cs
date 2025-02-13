using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace Serialib_Port
{
    public static class SerialPortInfoNative
    {
        private const string LibraryName = "libserialib";

        static SerialPortInfoNative()
        {
            NativeLibrary.SetDllImportResolver(typeof(SerialPortInfoNative).Assembly, ImportResolver);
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

        [DllImport(LibraryName)]
        public static extern IntPtr CreatePortEnumerator();

        [DllImport(LibraryName)]
        public static extern void DestroyPortEnumerator(IntPtr handle);

        [DllImport(LibraryName)]
        public static extern int GetPortsCount(IntPtr handle);

        [DllImport(LibraryName)]
        public static extern bool GetPortInfo(IntPtr handle, int index,
            StringBuilder port, StringBuilder description,
            StringBuilder manufacturer, StringBuilder hardwareID,
            StringBuilder parentDescription, StringBuilder parentManufacturer,
            StringBuilder parentHardwareID, int bufferSize);

        [DllImport(LibraryName)]
        public static extern void RefreshPorts(IntPtr handle);
    }
}
