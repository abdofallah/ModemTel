namespace Serialib_Port
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.InteropServices;
    using System.Text;

    public class SerialPortInfo : IDisposable
    {
        private IntPtr handle;
        private bool disposed = false;
        private const int BUFFER_SIZE = 256;

        [DllImport("serialib.dll")]
        private static extern IntPtr CreatePortEnumerator();

        [DllImport("serialib.dll")]
        private static extern void DestroyPortEnumerator(IntPtr handle);

        [DllImport("serialib.dll")]
        private static extern int GetPortsCount(IntPtr handle);

        [DllImport("serialib.dll")]
        private static extern bool GetPortInfo(IntPtr handle, int index, StringBuilder port,
            StringBuilder description, StringBuilder manufacturer, StringBuilder hardwareID, int bufferSize);

        [DllImport("serialib.dll")]
        private static extern void RefreshPorts(IntPtr handle);

        public class PortInfo
        {
            public string Port { get; set; }
            public string Description { get; set; }
            public string Manufacturer { get; set; }
            public string HardwareID { get; set; }
        }

        public SerialPortInfo()
        {
            handle = CreatePortEnumerator();
        }

        public List<PortInfo> GetAvailablePorts()
        {
            var ports = new List<PortInfo>();
            int count = GetPortsCount(handle);

            for (int i = 0; i < count; i++)
            {
                var port = new StringBuilder(BUFFER_SIZE);
                var description = new StringBuilder(BUFFER_SIZE);
                var manufacturer = new StringBuilder(BUFFER_SIZE);
                var hardwareID = new StringBuilder(BUFFER_SIZE);

                if (GetPortInfo(handle, i, port, description, manufacturer, hardwareID, BUFFER_SIZE))
                {
                    ports.Add(new PortInfo
                    {
                        Port = port.ToString(),
                        Description = description.ToString(),
                        Manufacturer = manufacturer.ToString(),
                        HardwareID = hardwareID.ToString()
                    });
                }
            }

            return ports;
        }

        public void Refresh()
        {
            RefreshPorts(handle);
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
                    DestroyPortEnumerator(handle);
                    handle = IntPtr.Zero;
                }

                disposed = true;
            }
        }

        ~SerialPortInfo()
        {
            Dispose(false);
        }
    }
}
