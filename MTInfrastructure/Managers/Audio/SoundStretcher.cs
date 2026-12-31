using System.Runtime.InteropServices;

namespace MTInfrastructure.Managers.Audio
{
    public class SoundStretcher
    {
        private const int HalfWidth = 8;

        private short[] _buffer = new short[HalfWidth];
        private double _next = HalfWidth;
        private double _step = 1;

        public byte[] Process(byte[] data, double step)
        {
            if (step != 1) _step = step;
            bool isStopping = step == 1;
            if (isStopping && _step == 1)
            {
                Keep(Join(data), HalfWidth);
                return data;
            }

            short[] input = Join(data);
            var output = new List<short>(input.Length);
            while ((int)_next + HalfWidth < input.Length)
            {
                if (isStopping && _next == Math.Floor(_next))
                {
                    _step = 1;
                    output.AddRange(input.AsSpan((int)_next).ToArray());
                    _next = input.Length;
                    break;
                }

                output.Add(Interpolate(input, _next));
                double following = _next + _step;
                if (isStopping) following = StopAtWholeSample(_next, following);
                _next = following;
            }

            Keep(input, input.Length - (int)_next + HalfWidth);
            return MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(output)).ToArray();
        }

        public byte[] Flush()
        {
            byte[] rest = MemoryMarshal.AsBytes(_buffer.AsSpan((int)_next)).ToArray();
            Reset();
            return rest;
        }

        public void Reset()
        {
            _buffer = new short[HalfWidth];
            _next = HalfWidth;
            _step = 1;
        }

        private static double StopAtWholeSample(double current, double following)
        {
            double fraction = current - Math.Floor(current);
            double nextFraction = following - Math.Floor(following);
            if (following - current > 1) return nextFraction < fraction ? Math.Floor(following) : following;
            return nextFraction > fraction && fraction > 0 ? Math.Ceiling(following) : following;
        }

        private short[] Join(byte[] data)
        {
            var samples = MemoryMarshal.Cast<byte, short>(data);
            var joined = new short[_buffer.Length + samples.Length];
            _buffer.CopyTo(joined, 0);
            samples.CopyTo(joined.AsSpan(_buffer.Length));
            return joined;
        }

        private void Keep(short[] input, int count)
        {
            _buffer = input[^count..];
            _next = HalfWidth + (_next - Math.Floor(_next));
        }

        private static short Interpolate(short[] input, double position)
        {
            int index = (int)position;
            double fraction = position - index;
            if (fraction == 0) return input[index];

            double sine = Math.Sin(Math.PI * fraction);
            double sum = 0;
            double weights = 0;
            for (int i = 1 - HalfWidth; i <= HalfWidth; i++)
            {
                double distance = i - fraction;
                double weight = (i % 2 == 0 ? -sine : sine) / (Math.PI * distance) * (1 + Math.Cos(Math.PI * distance / HalfWidth));
                sum += weight * input[index + i];
                weights += weight;
            }
            return (short)Math.Clamp(Math.Round(sum / weights), short.MinValue, short.MaxValue);
        }
    }
}
