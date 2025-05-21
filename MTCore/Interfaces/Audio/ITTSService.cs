namespace MTCore.Interfaces.Audio
{
    public interface ITTSService
    {
        Task<byte[]> SpeakAsync(string text, int audioSampleRate, int audioBitrate, string? voice, string? language);
    }
}
