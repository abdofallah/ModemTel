using MTCore.Interfaces.Proxy;
using MTInfrastructure.Managers.Proxy.DataPath;
using System.Net.Sockets;

namespace MTInfrastructure.Managers.Proxy
{
    public class ProxyProtocolException : Exception
    {
        public ProxyProtocolException(string message) : base(message) { }
    }

    public class ProxyBufferedConnection : IDisposable
    {
        private const int BufferSize = 32 * 1024;

        private readonly IModemDataConnection _connection;
        private byte[] _buffer = new byte[4096];
        private int _start = 0;
        private int _end = 0;

        public ProxyBufferedConnection(IModemDataConnection connection)
        {
            _connection = connection;
        }

        public ProxyBufferedConnection(Socket socket) : this(new SocketDataConnection(socket)) { }

        public int Buffered => _end - _start;

        public async ValueTask<byte> PeekByte(CancellationToken cancellationToken)
        {
            if (Buffered == 0 && await Fill(cancellationToken) == 0) throw new ProxyProtocolException("The connection was closed");
            return _buffer[_start];
        }

        public async ValueTask<byte[]> ReadExact(int count, CancellationToken cancellationToken)
        {
            while (Buffered < count)
            {
                if (await Fill(cancellationToken) == 0) throw new ProxyProtocolException("The connection was closed");
            }
            byte[] data = _buffer.AsSpan(_start, count).ToArray();
            _start += count;
            return data;
        }

        public byte[]? TryTakeHead()
        {
            int index = _buffer.AsSpan(_start, Buffered).IndexOf("\r\n\r\n"u8);
            if (index < 0) return null;

            byte[] head = _buffer.AsSpan(_start, index + 4).ToArray();
            _start += head.Length;
            return head;
        }

        public async ValueTask<int> Fill(CancellationToken cancellationToken, int maximum = int.MaxValue)
        {
            if (_start == _end) _start = _end = 0;
            if (_end == _buffer.Length)
            {
                if (_start > 0)
                {
                    Buffer.BlockCopy(_buffer, _start, _buffer, 0, Buffered);
                    _end -= _start;
                    _start = 0;
                }
                else
                {
                    if (_buffer.Length >= BufferSize) throw new ProxyProtocolException("The header is too large");
                    Array.Resize(ref _buffer, BufferSize);
                }
            }

            int count = await _connection.Read(_buffer.AsMemory(_end, Math.Min(maximum, _buffer.Length - _end)), cancellationToken);
            _end += count;
            return count;
        }

        public ValueTask WaitForData(CancellationToken cancellationToken)
        {
            return Buffered > 0 ? ValueTask.CompletedTask : _connection.WaitForData(cancellationToken);
        }

        public ValueTask<int> Read(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (Buffered == 0) return _connection.Read(buffer, cancellationToken);
            return ValueTask.FromResult(TakeBuffered(buffer.Span));
        }

        public int TakeBuffered(Span<byte> buffer)
        {
            int count = Math.Min(buffer.Length, Buffered);
            _buffer.AsSpan(_start, count).CopyTo(buffer);
            _start += count;
            return count;
        }

        public ValueTask Write(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            return _connection.Write(data, cancellationToken);
        }

        public void CompleteSending()
        {
            _connection.CompleteSending();
        }

        public void Abort()
        {
            _connection.Abort();
        }

        public void Dispose()
        {
            _connection.Dispose();
        }
    }
}
