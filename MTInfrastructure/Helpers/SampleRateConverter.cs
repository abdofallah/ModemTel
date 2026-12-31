using System.Numerics;
using System.Runtime.InteropServices;

namespace MTInfrastructure.Helpers
{
    public static class SampleRateConverter
    {
        private const int TapsPerSample = 80;
        private const double Cutoff = 0.4675;
        private const double KaiserBeta = 7.86;
        private const int MaxPhases = 2048;

        public static float[] Convert(float[] sound, int sourceRate, int targetRate)
        {
            if (sourceRate == targetRate || sound.Length == 0) return sound;

            int divisor = (int)BigInteger.GreatestCommonDivisor(sourceRate, targetRate);
            int phases = Math.Min(targetRate / divisor, MaxPhases);
            int half = (int)Math.Ceiling(TapsPerSample * Math.Max(1.0, (double)sourceRate / targetRate) / 2);
            var filters = new float[phases + 1][];

            var padded = new float[sound.Length + 2 * half + 1];
            sound.CopyTo(padded, half);
            var output = new float[(int)Math.Round((double)sound.Length * targetRate / sourceRate)];
            for (int i = 0; i < output.Length; i++)
            {
                long position = (long)i * sourceRate;
                int index = (int)(position / targetRate);
                int phase = (int)Math.Round((double)(position % targetRate) / targetRate * phases);
                filters[phase] ??= CreateFilter((double)phase / phases, half, Cutoff * Math.Min(sourceRate, targetRate) / sourceRate);
                output[i] = Multiply(filters[phase], padded, index + 1);
            }
            return output;
        }

        public static float[] FromPcm16(byte[] pcm)
        {
            var sound = new float[pcm.Length / 2];
            for (int i = 0; i < sound.Length; i++) sound[i] = BitConverter.ToInt16(pcm, i * 2) / 32768f;
            return sound;
        }

        public static byte[] ToPcm16(float[] sound)
        {
            var pcm = new byte[sound.Length * 2];
            for (int i = 0; i < sound.Length; i++)
            {
                short sample = (short)Math.Clamp(MathF.Round(sound[i] * 32768f), short.MinValue, short.MaxValue);
                pcm[i * 2] = (byte)sample;
                pcm[i * 2 + 1] = (byte)(sample >> 8);
            }
            return pcm;
        }

        private static float[] CreateFilter(double fraction, int half, double cutoff)
        {
            var filter = new double[2 * half];
            for (int i = 0; i < filter.Length; i++)
            {
                double distance = i + 1 - half - fraction;
                double angle = 2 * Math.PI * cutoff * distance;
                double place = distance / half;
                double window = Math.Abs(place) >= 1 ? 0 : Bessel(KaiserBeta * Math.Sqrt(1 - place * place));
                filter[i] = (angle == 0 ? 1 : Math.Sin(angle) / angle) * window;
            }
            double sum = filter.Sum();
            return filter.Select(value => (float)(value / sum)).ToArray();
        }

        private static float Multiply(float[] filter, float[] sound, int start)
        {
            var values = new ReadOnlySpan<float>(sound, start, filter.Length);
            var filterBlocks = MemoryMarshal.Cast<float, Vector<float>>(filter);
            var soundBlocks = MemoryMarshal.Cast<float, Vector<float>>(values);
            var total = Vector<float>.Zero;
            for (int block = 0; block < filterBlocks.Length; block++) total += filterBlocks[block] * soundBlocks[block];

            float sum = Vector.Sum(total);
            for (int i = filterBlocks.Length * Vector<float>.Count; i < filter.Length; i++) sum += filter[i] * values[i];
            return sum;
        }

        private static double Bessel(double x)
        {
            double sum = 1;
            double term = 1;
            for (int k = 1; term > sum * 1e-12; k++)
            {
                term *= x / (2 * k) * (x / (2 * k));
                sum += term;
            }
            return sum;
        }
    }
}