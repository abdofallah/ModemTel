using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Serialib_Port
{
    public class SerialPort : IDisposable
    {
        private IntPtr _handle;
        private bool _disposed;

        public SerialPort()
        {
            _handle = SerialPortNative.CreateSerialLib();
        }

        public bool Open(string device, uint baudRate)
        {
            if (!device.StartsWith("\\\\.\\COM"))
            {
                device = $"\\\\.\\{device}";
            }

            return SerialPortNative.OpenDevice(_handle, device, baudRate) == 1;
        }

        public bool IsOpen => SerialPortNative.IsDeviceOpen(_handle);

        public void Close()
        {
            SerialPortNative.CloseDevice(_handle);
        }

        public int WriteString(string text)
        {
            return SerialPortNative.WriteString(_handle, text);
        }

        public string ReadString(char finalChar, uint maxBytes, uint timeout)
        {
            var buffer = new StringBuilder((int)maxBytes);
            int result = SerialPortNative.ReadString(_handle, buffer, finalChar, maxBytes, timeout);
            return result > 0 ? buffer.ToString() : $"NATIVERROR: {result}";
        }

        public int WriteBytes(byte[] data)
        {
            return SerialPortNative.WriteBytes(_handle, data, (uint)data.Length);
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
