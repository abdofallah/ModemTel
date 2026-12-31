using MTInfrastructure.Managers.Audio;
using System.Buffers.Binary;
using System.Threading.Channels;

namespace MTInfrastructure.Managers.Live
{
    public class CallListener : ICallAudioSink
    {
        public const int HeaderBytes = 8;
        private const int MaxQueuedFrames = 50;

        private readonly Channel<CallAudioFrame> _queue = Channel.CreateBounded<CallAudioFrame>(new BoundedChannelOptions(MaxQueuedFrames)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        });
        private int _closeCode;
        private long _firstPosition = -1;

        public int CloseCode => _closeCode;
        public ChannelReader<CallAudioFrame> Frames => _queue.Reader;

        public void Write(CallAudioFrame frame)
        {
            if (_firstPosition < 0) _firstPosition = frame.Position;
            _queue.Writer.TryWrite(frame);
        }

        public void Complete()
        {
            _queue.Writer.TryComplete();
        }

        public void RequestClose(int closeCode)
        {
            Interlocked.CompareExchange(ref _closeCode, closeCode, 0);
            _queue.Writer.TryComplete();
        }

        public byte[] Encode(byte side, CallAudioFrame frame)
        {
            byte[] sound = side == 0 ? frame.Remote : frame.App;
            var message = new byte[HeaderBytes + sound.Length];
            message[0] = side;
            BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(4), (uint)(frame.Position - _firstPosition));
            sound.CopyTo(message, HeaderBytes);
            return message;
        }
    }
}
