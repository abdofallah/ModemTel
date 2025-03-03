using System.Runtime.InteropServices;
using System.Text;

namespace Serialib_Port
{
    public static class SerialPortNative
    {
        [DllImport(SerialNativeLibrary.LibraryName)]
        public static extern IntPtr CreateSerialLib();

        [DllImport(SerialNativeLibrary.LibraryName)]
        public static extern void DestroySerialLib(IntPtr handle);

        [DllImport(SerialNativeLibrary.LibraryName)]
        public static extern char OpenDevice(IntPtr handle, string device, uint bauds);

        [DllImport(SerialNativeLibrary.LibraryName)]
        public static extern bool IsDeviceOpen(IntPtr handle);

        [DllImport(SerialNativeLibrary.LibraryName)]
        public static extern void CloseDevice(IntPtr handle);

        [DllImport(SerialNativeLibrary.LibraryName)]
        public static extern int WriteString(IntPtr handle, string text);

        [DllImport(SerialNativeLibrary.LibraryName)]
        public static extern int ReadString(IntPtr handle, StringBuilder receivedString,
            char finalChar, uint maxNbBytes, uint timeOut_ms);

        [DllImport(SerialNativeLibrary.LibraryName)]
        public static extern int WriteBytes(IntPtr handle, byte[] buffer, uint nbBytes, uint timeOut_ms);

        [DllImport(SerialNativeLibrary.LibraryName)]
        public static extern int ReadBytes(IntPtr handle, byte[] buffer,
            uint maxNbBytes, uint timeOut_ms);

        [DllImport(SerialNativeLibrary.LibraryName)]
        public static extern bool FlushReceiver(IntPtr handle);
    }
}
