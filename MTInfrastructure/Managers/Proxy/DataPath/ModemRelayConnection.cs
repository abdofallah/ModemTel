using MTCore.Interfaces.Proxy;
using System.Buffers;
using System.Buffers.Binary;
using System.Net.Sockets;

namespace MTInfrastructure.Managers.Proxy.DataPath
{
    public class ModemRelayConnection : IModemDataConnection
    {
        private const byte DataFrame = 0;
        private const byte EndFrame = 1;
        private const int HeaderLength = 3;
        private const int MaxFrame = 16 * 1024;

        private readonly SocketDataConnection _relay;
        private readonly byte[] _header = new byte[HeaderLength];
        private int _headerBytes = 0;
        private int _frameLeft = 0;
        private bool _isEnded = false;

        public ModemRelayConnection(SocketDataConnection relay)
        {
            _relay = relay;
        }

        public ValueTask WaitForData(CancellationToken cancellationToken)
        {
            return _isEnded ? ValueTask.CompletedTask : _relay.WaitForData(cancellationToken);
        }

        public async ValueTask<int> Read(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (buffer.Length == 0) return 0;
            while (_frameLeft == 0)
            {
                if (_isEnded) return 0;
                await ReadHeader(cancellationToken);
            }

            int count = await _relay.Read(buffer[..Math.Min(buffer.Length, _frameLeft)], cancellationToken);
            if (count == 0) throw new SocketException((int)SocketError.ConnectionReset);
            _frameLeft -= count;
            return count;
        }

        public async ValueTask Write(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            byte[] frame = ArrayPool<byte>.Shared.Rent(HeaderLength + MaxFrame);
            try
            {
                while (data.Length > 0)
                {
                    int count = Math.Min(data.Length, MaxFrame);
                    frame[0] = DataFrame;
                    BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(1), (ushort)count);
                    data.Span[..count].CopyTo(frame.AsSpan(HeaderLength));
                    await _relay.Write(frame.AsMemory(0, HeaderLength + count), cancellationToken);
                    data = data[count..];
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(frame);
            }
        }

        public void CompleteSending()
        {
            _ = SendEnd();
        }

        public void Abort()
        {
            _relay.Abort();
        }

        public void Dispose()
        {
            _relay.Dispose();
        }

        private async Task SendEnd()
        {
            try
            {
                await _relay.Write(new byte[] { EndFrame, 0, 0 }, CancellationToken.None);
            }
            catch (SocketException) { /* Ignore */ }
            catch (ObjectDisposedException) { /* Ignore */ }
        }

        private async ValueTask ReadHeader(CancellationToken cancellationToken)
        {
            while (_headerBytes < HeaderLength)
            {
                int count = await _relay.Read(_header.AsMemory(_headerBytes), cancellationToken);
                if (count == 0) throw new SocketException((int)SocketError.ConnectionReset);
                _headerBytes += count;
            }
            _headerBytes = 0;

            int length = BinaryPrimitives.ReadUInt16BigEndian(_header.AsSpan(1));
            if (_header[0] == DataFrame) _frameLeft = length;
            else if (_header[0] == EndFrame && length == 0) _isEnded = true;
            else throw new SocketException((int)SocketError.ConnectionReset);
        }
    }
}
