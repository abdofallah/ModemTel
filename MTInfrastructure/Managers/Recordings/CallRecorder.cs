using MTInfrastructure.Managers.Audio;
using System.Threading.Channels;

namespace MTInfrastructure.Managers.Recordings
{
    public class CallRecorder : ICallAudioSink
    {
        private const int MaxQueuedFrames = 1500;
        private const long MaxSamples = 1000000000;

        private readonly Channel<CallAudioFrame> _queue = Channel.CreateBounded<CallAudioFrame>(new BoundedChannelOptions(MaxQueuedFrames)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true
        });
        private readonly long _startPosition;
        private volatile bool _hasLostFrames;

        public CallRecorder(long startPosition = 0)
        {
            _startPosition = startPosition;
        }

        public void Write(CallAudioFrame frame)
        {
            if (frame.Position + frame.Remote.Length / 2 <= _startPosition) return;
            if (!_queue.Writer.TryWrite(frame)) _hasLostFrames = true;
        }

        public void Complete()
        {
            _queue.Writer.TryComplete();
        }

        public async Task<string?> RunAsync(StereoWavFile file, int sampleRate, Func<bool> hasSpace)
        {
            string? problem = null;
            long? nextPosition = null;
            long nextFlush = sampleRate;

            await foreach (var frame in _queue.Reader.ReadAllAsync())
            {
                long missing = frame.Position - (nextPosition ?? frame.Position);
                if (missing > 0)
                {
                    problem = RecordingProblems.DiskTooSlow;
                    file.AppendSilence(missing);
                }

                file.Append(frame.Remote, frame.App);
                nextPosition = frame.Position + frame.Remote.Length / 2;

                if (file.Samples < nextFlush) continue;
                file.Flush();
                nextFlush = file.Samples + sampleRate;
                if (!hasSpace()) return RecordingProblems.DiskFull;
                if (file.Samples >= MaxSamples) return RecordingProblems.TooLong;
            }

            file.Flush();
            return problem ?? (_hasLostFrames ? RecordingProblems.DiskTooSlow : null);
        }
    }

    public static class RecordingProblems
    {
        public const string DiskFull = "The disk is full";
        public const string DiskTooSlow = "Parts are missing because the disk was too slow";
        public const string WriteFailed = "The file could not be written";
        public const string TooLong = "The recording reached its maximum length";
        public const string NoSound = "The call ended before any sound was recorded";
        public const string AppStopped = "ModemTel was stopped during the call";
        public const string FileMissing = "The file is missing";

        private const int DiskFullError = unchecked((int)0x80070070);
        private const int HandleDiskFullError = unchecked((int)0x80070027);

        public static string GetWriteProblem(Exception exception)
        {
            return exception.HResult is DiskFullError or HandleDiskFullError ? DiskFull : WriteFailed;
        }
    }
}
