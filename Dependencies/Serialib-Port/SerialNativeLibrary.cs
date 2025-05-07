using System.Reflection;
using System.Runtime.InteropServices;

namespace Serialib_Port
{
    public static class SerialNativeLibrary
    {
        public const string LibraryName = "libserialib";
        private static bool _isInitialized;
        private static readonly object _lock = new object();

        static SerialNativeLibrary()
        {
            Initialize();
        }

        public static void Initialize()
        {
            lock (_lock)
            {
                if (!_isInitialized)
                {
                    NativeLibrary.SetDllImportResolver(typeof(SerialNativeLibrary).Assembly, ImportResolver);
                    _isInitialized = true;
                }
            }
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

            Console.WriteLine("Loading SerialLib DLL from: " + libraryPath);

            return libraryPath;
        }
    }
}
