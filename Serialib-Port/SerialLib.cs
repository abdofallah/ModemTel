namespace Serialib_Port
{
    using System;
    using System.Runtime.InteropServices;
    using System.Text;

    public class SerialLib : IDisposable
    {
        private IntPtr handle;
        private bool disposed = false;

        [DllImport("libserialib.dll")]
        private static extern IntPtr CreateSerialLib();

        [DllImport("libserialib.dll")]
        private static extern void DestroySerialLib(IntPtr handle);

        [DllImport("libserialib.dll")]
        private static extern char OpenDevice(IntPtr handle, string device, uint bauds);

        [DllImport("libserialib.dll")]
        private static extern bool IsDeviceOpen(IntPtr handle);

        [DllImport("libserialib.dll")]
        private static extern void CloseDevice(IntPtr handle);

        [DllImport("libserialib.dll")]
        private static extern int WriteString(IntPtr handle, string text);

        [DllImport("libserialib.dll")]
        private static extern int ReadString(IntPtr handle, StringBuilder receivedString, char finalChar, uint maxNbBytes, uint timeOut_ms);

        [DllImport("libserialib.dll")]
        private static extern int WriteBytes(IntPtr handle, byte[] buffer, uint nbBytes);

        [DllImport("libserialib.dll")]
        private static extern int ReadBytes(IntPtr handle, byte[] buffer, uint maxNbBytes, uint timeOut_ms);

        [DllImport("libserialib.dll")]
        private static extern bool FlushReceiver(IntPtr handle);

        public SerialLib()
        {
            handle = CreateSerialLib();
        }

        public char OpenDevice(string device, uint bauds)
        {
            return OpenDevice(handle, device, bauds);
        }

        public bool IsDeviceOpen()
        {
            return IsDeviceOpen(handle);
        }

        public void CloseDevice()
        {
            CloseDevice(handle);
        }

        public int WriteString(string text)
        {
            return WriteString(handle, text);
        }

        public int ReadString(StringBuilder receivedString, char finalChar, uint maxNbBytes, uint timeOut_ms)
        {
            return ReadString(handle, receivedString, finalChar, maxNbBytes, timeOut_ms);
        }

        public int WriteBytes(byte[] buffer)
        {
            return WriteBytes(handle, buffer, (uint)buffer.Length);
        }

        public int ReadBytes(byte[] buffer, uint timeOut_ms)
        {
            return ReadBytes(handle, buffer, (uint)buffer.Length, timeOut_ms);
        }

        public bool FlushReceiver()
        {
            return FlushReceiver(handle);
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!disposed)
            {
                if (disposing)
                {
                    // Dispose managed resources
                }

                // Dispose unmanaged resources
                if (handle != IntPtr.Zero)
                {
                    DestroySerialLib(handle);
                    handle = IntPtr.Zero;
                }

                disposed = true;
            }
        }

        ~SerialLib()
        {
            Dispose(false);
        }
    }
}
