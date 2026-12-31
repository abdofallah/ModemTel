using System.Globalization;

namespace MTInfrastructure.Managers.Audio
{
    public record CallAudioFrame(long Position, byte[] Remote, byte[] App);

    public class CallAudioTracks
    {
        private const int FrameMs = 40;
        private const int AppLeadMs = 100;
        private const int MaxRemoteAheadMs = 200;
        private const int MinLossMs = 80;
        private const int SameGapMs = 200;
        private const int MaxNamedGaps = 5;

        private readonly int _samplesPerMs;
        private readonly long _maxAppAhead;
        private readonly Track _remote = new Track();
        private readonly Track _app = new Track();
        private readonly LinkedList<(byte[] Samples, int Count, long ArrivedAt)> _arrivals = new LinkedList<(byte[], int, long)>();
        private readonly ClockDifference _clockDifference = new ClockDifference();
        private readonly ClockDriftCorrector _remoteDrift;
        private readonly ClockDriftCorrector _appDrift;
        private long _receivedEnd;
        private bool _hasRemote;
        private readonly List<long> _gapStarts = new List<long>();
        private long _remoteStart;
        private long _lastGapEnd;
        private int _gapCount;

        public CallAudioTracks(int sampleRate, TimeSpan maxAppAhead)
        {
            _samplesPerMs = sampleRate / 1000;
            _maxAppAhead = (long)maxAppAhead.TotalMilliseconds * _samplesPerMs;
            FrameSamples = FrameMs * _samplesPerMs;
            _remoteDrift = new ClockDriftCorrector(_samplesPerMs, false);
            _appDrift = new ClockDriftCorrector(_samplesPerMs, true);
        }

        public int FrameSamples { get; }
        public long Position { get; private set; }
        public long MissingRemoteSamples { get; private set; }
        public long DroppedRemoteSamples { get; private set; }
        public double ClockDifferencePercent => _clockDifference.Percent;

        public void AddRemote(byte[] data, long now)
        {
            byte[] samples = _remote.JoinSplitSample(data);
            if (samples.Length >= 2) _arrivals.AddLast((samples, samples.Length / 2, now));
        }

        public void AddApp(byte[] data, long now)
        {
            byte[] samples = _app.JoinSplitSample(data);
            long wantedEnd = now + AppLeadMs * _samplesPerMs;
            if (_app.End <= now)
            {
                _app.End = wantedEnd;
                _appDrift.Reset();
            }
            samples = _appDrift.Correct(samples, Math.Min(0, _app.End - wantedEnd));

            long room = now + _maxAppAhead - _app.End;
            int count = (int)Math.Clamp(room, 0, samples.Length / 2);
            if (count > 0) _app.Append(samples, count);
        }

        public void ClearApp(long now)
        {
            _app.CutAt(now + AppLeadMs * _samplesPerMs);
            _appDrift.Reset();
        }

        public bool TryRead(long until, out CallAudioFrame? frame)
        {
            frame = null;
            long frameEnd = Position + FrameSamples;
            if (frameEnd > until) return false;

            PlaceRemote(frameEnd);
            if (_hasRemote && _arrivals.Count == 0 && _remote.End < frameEnd) AppendRest(_remote, _remoteDrift);
            if (_app.End < frameEnd) AppendRest(_app, _appDrift);

            frame = new CallAudioFrame(Position, _remote.Read(Position, FrameSamples), _app.Read(Position, FrameSamples));
            Position = frameEnd;
            return true;
        }

        private void PlaceRemote(long frameEnd)
        {
            while (_arrivals.First is { } first && _remote.End < frameEnd)
            {
                var (samples, count, arrivedAt) = first.Value;
                if (_hasRemote && _remote.End > arrivedAt + MaxRemoteAheadMs * _samplesPerMs)
                {
                    DroppedRemoteSamples += count;
                    _arrivals.RemoveFirst();
                    continue;
                }

                long lost = _hasRemote ? GetLostSamples() : 0;
                long start = _hasRemote ? _remote.End + lost : Math.Max(Position, arrivedAt - count);
                if (start >= frameEnd) return;

                _arrivals.RemoveFirst();
                if (_hasRemote) AddGap(_remote.End, Math.Min(start + count, Math.Max(start, Position)));
                else _remoteStart = start;
                if (lost > 0) AppendRest(_remote, _remoteDrift);
                _receivedEnd = _hasRemote ? _receivedEnd + lost + count : start + count;
                _remote.End = start;
                _hasRemote = true;

                _clockDifference.Add(arrivedAt, _receivedEnd - arrivedAt);
                samples = _remoteDrift.Correct(samples, start + count - arrivedAt);
                _remote.Append(samples, samples.Length / 2);
            }
        }

        private void AddGap(long start, long end)
        {
            if (end <= start) return;
            MissingRemoteSamples += end - start;
            bool isSameGap = _gapCount > 0 && start - _lastGapEnd <= SameGapMs * _samplesPerMs;
            _lastGapEnd = end;
            if (isSameGap) return;
            if (++_gapCount <= MaxNamedGaps) _gapStarts.Add(start - _remoteStart);
        }

        public string DescribeGaps()
        {
            if (_gapCount == 0) return string.Empty;
            var times = _gapStarts.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s / (1000.0 * _samplesPerMs):0.0} s")).ToList();
            string named = times.Count == 1 ? times[0] : $"{string.Join(", ", times.Take(times.Count - 1))} and {times[^1]}";
            string more = _gapCount > times.Count ? $", and {_gapCount - times.Count} more" : string.Empty;
            return $" {(_gapCount == 1 ? "Gap" : "Gaps")} at {named} after the sound started{more}.";
        }

        private long GetLostSamples()
        {
            long end = _remote.End;
            long late = long.MaxValue;
            foreach (var arrival in _arrivals)
            {
                end += arrival.Count;
                late = Math.Min(late, arrival.ArrivedAt - end + _remoteDrift.UsualLead);
                if (late <= MinLossMs * _samplesPerMs) return 0;
            }
            return late;
        }

        private static void AppendRest(Track track, ClockDriftCorrector drift)
        {
            byte[] rest = drift.Flush();
            if (rest.Length > 0) track.Append(rest, rest.Length / 2);
        }

        private class Track
        {
            private readonly LinkedList<(long Start, byte[] Data, int Count)> _chunks = new LinkedList<(long, byte[], int)>();
            private byte? _splitByte;

            public long End { get; set; }

            public byte[] JoinSplitSample(byte[] data)
            {
                if (_splitByte == null && data.Length % 2 == 0) return data;

                byte[] joined = _splitByte is byte first ? data.Prepend(first).ToArray() : data;
                _splitByte = joined.Length % 2 == 0 ? null : joined[^1];
                return joined;
            }

            public void Append(byte[] data, int count)
            {
                _chunks.AddLast((End, data, count));
                End += count;
            }

            public void CutAt(long position)
            {
                _splitByte = null;
                while (_chunks.Last is { } last && last.Value.Start >= position) _chunks.RemoveLast();
                if (_chunks.Last is { } cut && cut.Value.Start + cut.Value.Count > position)
                {
                    cut.Value = (cut.Value.Start, cut.Value.Data, (int)(position - cut.Value.Start));
                }
                End = Math.Min(End, position);
            }

            public byte[] Read(long position, int count)
            {
                var frame = new byte[count * 2];
                while (_chunks.First is { } node && node.Value.Start < position + count)
                {
                    var (start, data, length) = node.Value;
                    long from = Math.Max(start, position);
                    long to = Math.Min(start + length, position + count);
                    if (to > from) Buffer.BlockCopy(data, (int)(from - start) * 2, frame, (int)(from - position) * 2, (int)(to - from) * 2);

                    if (start + length > position + count) break;
                    _chunks.RemoveFirst();
                }
                return frame;
            }
        }
    }
}
