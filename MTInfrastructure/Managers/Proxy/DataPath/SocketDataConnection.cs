using MTCore.Interfaces.Proxy;
using System.Net.Sockets;

namespace MTInfrastructure.Managers.Proxy.DataPath
{
    public class SocketDataConnection : IModemDataConnection
    {
        private readonly Socket _socket;

        public SocketDataConnection(Socket socket)
        {
            _socket = socket;
        }

        public async ValueTask WaitForData(CancellationToken cancellationToken)
        {
            await _socket.ReceiveAsync(Memory<byte>.Empty, SocketFlags.None, cancellationToken);
        }

        public ValueTask<int> Read(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            return _socket.ReceiveAsync(buffer, SocketFlags.None, cancellationToken);
        }

        public async ValueTask Write(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            while (data.Length > 0)
            {
                int sent = await _socket.SendAsync(data, SocketFlags.None, cancellationToken);
                data = data[sent..];
            }
        }

        public void CompleteSending()
        {
            _socket.Shutdown(SocketShutdown.Send);
        }

        public void Abort()
        {
            try
            {
                _socket.LingerState = new LingerOption(true, 0);
            }
            catch (SocketException) { /* Ignore */ }
            catch (ObjectDisposedException) { /* Ignore */ }
            _socket.Dispose();
        }

        public void Dispose()
        {
            _socket.Dispose();
        }
    }
}
