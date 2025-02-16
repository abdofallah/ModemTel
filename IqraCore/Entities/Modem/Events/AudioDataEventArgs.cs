namespace IqraCore.Entities.Modem.Events
{
    public class AudioDataEventArgs : EventArgs
    {
        public byte[] Data { get; }
        public DateTime Timestamp { get; }
        public int SampleRate { get; }
        public int BitsPerSample { get; }
        public int Channels { get; }

        public AudioDataEventArgs(byte[] data, int sampleRate = 8000, int bitsPerSample = 16, int channels = 1)
        {
            Data = data;
            Timestamp = DateTime.UtcNow;
            SampleRate = sampleRate;
            BitsPerSample = bitsPerSample;
            Channels = channels;
        }
    }
}
