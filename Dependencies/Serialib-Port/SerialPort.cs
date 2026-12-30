using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Serialib_Port
{
    public class SerialPort : IDisposable
    {
        private const int ErrorRetryDelayMs = 10;

        private readonly WindowsSerialPort? _windowsPort;
        private readonly List<byte> _unread = new List<byte>();
        private readonly byte[] _chunk = new byte[4096];
        private IntPtr _handle;
        private bool _disposed;
        private bool _isOpened;

        public bool IsOpen => OperatingSystem.IsWindows() && _windowsPort != null
            ? _windowsPort.IsOpen
            : _isOpened && SerialPortNative.IsDeviceOpen(_handle);

        public SerialPort()
        {
            if (OperatingSystem.IsWindows())
            {
                _windowsPort = new WindowsSerialPort();
            }
            else
            {
                _handle = SerialPortNative.CreateSerialLib();
            }
            _isOpened = false;
        }

        public bool Open(string device, uint baudRate)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && device.StartsWith("COM"))
            {
                device = $"\\\\.\\{device}";
            }

            if (OperatingSystem.IsWindows() && _windowsPort != null)
            {
                _unread.Clear();
                return _windowsPort.Open(device, baudRate);
            }

            _isOpened = SerialPortNative.OpenDevice(_handle, device, baudRate) == 1;
            return _isOpened;
        }

        public void Close()
        {
            if (OperatingSystem.IsWindows() && _windowsPort != null)
            {
                _windowsPort.Close();
                return;
            }

            SerialPortNative.CloseDevice(_handle);
            _isOpened = false;
        }

        public int WriteString(string text)
        {
            if (OperatingSystem.IsWindows() && _windowsPort != null)
            {
                return WriteBytes(Encoding.UTF8.GetBytes(text), 1000);
            }
            return SerialPortNative.WriteString(_handle, text);
        }

        public string ReadString(char finalChar, uint maxBytes, uint timeout)
        {
            if (OperatingSystem.IsWindows() && _windowsPort != null)
            {
                return ReadLineWindows(_windowsPort, (byte)finalChar, (int)maxBytes, timeout);
            }

            var buffer = new StringBuilder((int)maxBytes);
            int result = SerialPortNative.ReadString(_handle, buffer, finalChar, maxBytes, timeout);
            string finalResult = result > 0 ? buffer.ToString() : $"NATIVERROR: {result}";            
            return finalResult;
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        private string ReadLineWindows(WindowsSerialPort port, byte finalByte, int maxBytes, uint timeout)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                int end = _unread.IndexOf(finalByte);
                if (end >= 0 || _unread.Count >= maxBytes)
                {
                    int length = end >= 0 ? end + 1 : maxBytes;
                    string line = Encoding.UTF8.GetString(_unread.GetRange(0, length).ToArray());
                    _unread.RemoveRange(0, length);
                    return line;
                }

                long remaining = timeout - clock.ElapsedMilliseconds;
                if (remaining <= 0) return "NATIVERROR: 0";

                int read = port.Read(_chunk, 0, _chunk.Length, (uint)remaining);
                if (read > 0)
                {
                    _unread.AddRange(_chunk.Take(read));
                }
                else if (read < 0)
                {
                    if (!port.IsOpen) return "NATIVERROR: -4";
                    Thread.Sleep(ErrorRetryDelayMs);
                }
            }
        }

        public int WriteBytes(byte[] data, uint timeout)
        {
            if (OperatingSystem.IsWindows() && _windowsPort != null)
            {
                int written = _windowsPort.Write(data, 0, data.Length, timeout);
                if (written < 0) return -1;
                return written == data.Length ? 1 : 0;
            }
            return SerialPortNative.WriteBytes(_handle, data, (uint)data.Length, timeout);
        }

        public byte[] ReadBytes(uint maxBytes, uint timeout)
        {
            if (OperatingSystem.IsWindows() && _windowsPort != null)
            {
                if (_unread.Count > 0)
                {
                    int count = (int)Math.Min(maxBytes, (uint)_unread.Count);
                    byte[] saved = _unread.GetRange(0, count).ToArray();
                    _unread.RemoveRange(0, count);
                    return saved;
                }

                var received = new byte[maxBytes];
                int read = _windowsPort.Read(received, 0, received.Length, timeout);
                if (read > 0)
                {
                    Array.Resize(ref received, read);
                    return received;
                }
                if (read < 0) Thread.Sleep(ErrorRetryDelayMs);
                return Array.Empty<byte>();
            }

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
            if (OperatingSystem.IsWindows() && _windowsPort != null)
            {
                return _windowsPort.FlushReceiver();
            }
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
                if (disposing && OperatingSystem.IsWindows())
                {
                    _windowsPort?.Dispose();
                }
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
