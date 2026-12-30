using SerialPortInternal = Serialib_Port.SerialPort;

namespace MTInfrastructure.Managers.Modem.Common
{
    public interface IAtPort : IDisposable
    {
        bool IsOpen { get; }
        bool Open(string device, uint baudRate);
        void Close();
        string ReadString(char finalChar, uint maxBytes, uint timeout);
        byte[] ReadBytes(uint maxBytes, uint timeout);
        int WriteBytes(byte[] data, uint timeout);
    }

    public class SerialAtPort : IAtPort
    {
        private readonly SerialPortInternal _port = new SerialPortInternal();

        public bool IsOpen => _port.IsOpen;
        public bool Open(string device, uint baudRate) => _port.Open(device, baudRate);
        public void Close() => _port.Close();
        public string ReadString(char finalChar, uint maxBytes, uint timeout) => _port.ReadString(finalChar, maxBytes, timeout);
        public byte[] ReadBytes(uint maxBytes, uint timeout) => _port.ReadBytes(maxBytes, timeout);
        public int WriteBytes(byte[] data, uint timeout) => _port.WriteBytes(data, timeout);
        public void Dispose() => _port.Dispose();
    }
}
