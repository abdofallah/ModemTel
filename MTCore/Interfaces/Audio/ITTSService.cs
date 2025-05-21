namespace MTCore.Interfaces.Audio
{
    public interface ITTSService
    {
        Task<byte[]> SpeakAsync(string text, string? voice, string? language);
    }
}
