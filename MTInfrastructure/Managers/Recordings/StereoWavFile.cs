using System.Buffers.Binary;
using System.Text;

namespace MTInfrastructure.Managers.Recordings
{
    public sealed class StereoWavFile : IDisposable
    {
        public const int HeaderBytes = 44;
        public const int BytesPerSample = 4;

        private readonly FileStream _stream;

        public StereoWavFile(string path, int sampleRate)
        {
            _stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
            _stream.Write(CreateHeader(sampleRate));
            _stream.Flush();
        }

        public long Samples { get; private set; }

        public void Append(byte[] left, byte[] right)
        {
            int samples = Math.Min(left.Length, right.Length) / 2;
            var data = new byte[samples * BytesPerSample];
            for (int i = 0; i < samples; i++)
            {
                data[i * 4] = left[i * 2];
                data[i * 4 + 1] = left[i * 2 + 1];
                data[i * 4 + 2] = right[i * 2];
                data[i * 4 + 3] = right[i * 2 + 1];
            }
            _stream.Write(data);
            Samples += samples;
        }

        public void AppendSilence(long samples)
        {
            var silence = new byte[8192];
            for (long left = samples * BytesPerSample; left > 0; left -= silence.Length)
            {
                _stream.Write(silence, 0, (int)Math.Min(left, silence.Length));
            }
            Samples += samples;
        }

        public void Flush()
        {
            _stream.Flush();
            WriteSizes(_stream, Samples * BytesPerSample);
            _stream.Flush();
        }

        public void Dispose()
        {
            _stream.Dispose();
        }

        public static long Repair(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
            if (stream.Length < HeaderBytes) return 0;

            long samples = (stream.Length - HeaderBytes) / BytesPerSample;
            stream.SetLength(HeaderBytes + samples * BytesPerSample);
            WriteSizes(stream, samples * BytesPerSample);
            return samples;
        }

        private static void WriteSizes(FileStream stream, long dataBytes)
        {
            var size = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)(HeaderBytes - 8 + dataBytes));
            stream.Position = 4;
            stream.Write(size);
            BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)dataBytes);
            stream.Position = HeaderBytes - 4;
            stream.Write(size);
            stream.Seek(0, SeekOrigin.End);
        }

        private static byte[] CreateHeader(int sampleRate)
        {
            using var header = new MemoryStream();
            using var writer = new BinaryWriter(header);
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(HeaderBytes - 8);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)2);
            writer.Write(sampleRate);
            writer.Write(sampleRate * BytesPerSample);
            writer.Write((short)BytesPerSample);
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(0);
            return header.ToArray();
        }
    }
}
