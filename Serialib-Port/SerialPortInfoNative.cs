using System.Runtime.InteropServices;
using System.Text;

namespace Serialib_Port
{
    public static class SerialPortInfoNative
    {
        [DllImport(SerialNativeLibrary.LibraryName)]
        public static extern IntPtr CreatePortEnumerator();

        [DllImport(SerialNativeLibrary.LibraryName)]
        public static extern void DestroyPortEnumerator(IntPtr handle);

        [DllImport(SerialNativeLibrary.LibraryName)]
        public static extern int GetPortsCount(IntPtr handle);

        [DllImport(SerialNativeLibrary.LibraryName)]
        public static extern bool GetPortInfo(IntPtr handle, int index,
            StringBuilder port, StringBuilder description,
            StringBuilder manufacturer, StringBuilder parentDescription,
            StringBuilder parentManufacturer, StringBuilder parentPort, int bufferSize);

        [DllImport(SerialNativeLibrary.LibraryName)]
        public static extern void RefreshPorts(IntPtr handle);
    }
}
