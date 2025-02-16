using System.Text;

namespace Serialib_Port
{
    public class PortInfo
    {
        public string Port { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Manufacturer { get; set; } = string.Empty;
        public string ParentDescription { get; set; } = string.Empty;
        public string ParentManufacturer { get; set; } = string.Empty;
        public string ParentPort { get; set; } = string.Empty;
    }

    public class SerialPortInfo : IDisposable
    {
        private IntPtr _handle;
        private bool _disposed;
        private const int BufferSize = 256;

        public SerialPortInfo()
        {
            _handle = SerialPortInfoNative.CreatePortEnumerator();
        }

        public IReadOnlyList<PortInfo> EnumeratePorts()
        {
            var ports = new List<PortInfo>();
            int count = SerialPortInfoNative.GetPortsCount(_handle);

            var portBuffer = new StringBuilder(BufferSize);
            var descBuffer = new StringBuilder(BufferSize);
            var mfgBuffer = new StringBuilder(BufferSize);
            var parentDescBuffer = new StringBuilder(BufferSize);
            var parentMfgBuffer = new StringBuilder(BufferSize);
            var parentPortBuffer = new StringBuilder(BufferSize);

            for (int i = 0; i < count; i++)
            {
                portBuffer.Clear();
                descBuffer.Clear();
                mfgBuffer.Clear();
                parentDescBuffer.Clear();
                parentMfgBuffer.Clear();
                parentPortBuffer.Clear();

                if (SerialPortInfoNative.GetPortInfo(_handle, i,
                    portBuffer, descBuffer, mfgBuffer,
                    parentDescBuffer, parentMfgBuffer, parentPortBuffer, BufferSize))
                {
                    ports.Add(new PortInfo
                    {
                        Port = portBuffer.ToString(),
                        Description = descBuffer.ToString(),
                        Manufacturer = mfgBuffer.ToString(),
                        ParentDescription = parentDescBuffer.ToString(),
                        ParentManufacturer = parentMfgBuffer.ToString(),
                        ParentPort = parentPortBuffer.ToString()
                    });
                }
            }

            return ports;
        }

        public void Refresh()
        {
            SerialPortInfoNative.RefreshPorts(_handle);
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
                    SerialPortInfoNative.DestroyPortEnumerator(_handle);
                    _handle = IntPtr.Zero;
                }
                _disposed = true;
            }
        }

        ~SerialPortInfo()
        {
            Dispose(false);
        }
    }
}
