namespace MTCore.Interfaces.Audio
{
    public interface ITTSService
    {
        Task<byte[]> SpeakAsync(string callSid, string modemImei, string text, string? voice, string? language, int loop);
    }
}
