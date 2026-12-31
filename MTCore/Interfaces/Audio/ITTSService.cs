using MTCore.Models.Audio;

namespace MTCore.Interfaces.Audio
{
    public interface ITTSService
    {
        List<SpeechVoiceModel> GetVoices();
        Task<byte[]> SpeakAsync(string text, int audioSampleRate, int audioBitrate, string? voice, string? language);
    }
}
