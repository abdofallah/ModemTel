using System.Runtime.InteropServices;
using System.Text;

namespace Serialib_Port
{
    public class SerialPort : IDisposable
    {
        private IntPtr _handle;
        private bool _disposed;
        private bool _isOpened;

        public bool IsOpen => _isOpened && SerialPortNative.IsDeviceOpen(_handle);

        public SerialPort()
        {
            _handle = SerialPortNative.CreateSerialLib();
            _isOpened = false;
        }

        public bool Open(string device, uint baudRate)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && device.StartsWith("COM"))
            {
                device = $"\\\\.\\{device}";
            }

            _isOpened = SerialPortNative.OpenDevice(_handle, device, baudRate) == 1;
            return _isOpened;
        }

        public void Close()
        {
            SerialPortNative.CloseDevice(_handle);
            _isOpened = false;
        }

        public int WriteString(string text)
        {
            return SerialPortNative.WriteString(_handle, text);
        }

        public string ReadString(char finalChar, uint maxBytes, uint timeout)
        {
            var buffer = new StringBuilder((int)maxBytes);
            int result = SerialPortNative.ReadString(_handle, buffer, finalChar, maxBytes, timeout);
            string finalResult = result > 0 ? buffer.ToString() : $"NATIVERROR: {result}";            
            return finalResult;
        }

        public int WriteBytes(byte[] data, uint timeout)
        {
            return SerialPortNative.WriteBytes(_handle, data, (uint)data.Length, timeout);
        }

        public byte[] ReadBytes(uint maxBytes, uint timeout)
        {
            var buffer = new byte[maxBytes];
            int bytesRead = SerialPortNative.ReadBytes(_handle, buffer, maxBytes, timeout);
            if (bytesRead > 0)
            {
                Array.Resize(ref buffer, bytesRead);
                return buffer;
            }
            return Array.Empty<byte>();
        }

        public bool FlushReceiver()
        {
            return SerialPortNative.FlushReceiver(_handle);
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (_handle != IntPtr.Zero)
                {
                    SerialPortNative.DestroySerialLib(_handle);
                    _handle = IntPtr.Zero;
                }
                _disposed = true;
            }
        }

        ~SerialPort()
        {
            Dispose(false);
        }
    }
}
