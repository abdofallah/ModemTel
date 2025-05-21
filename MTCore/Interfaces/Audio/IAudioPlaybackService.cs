namespace MTCore.Interfaces.Audio
{
    public interface IAudioPlaybackService
    {
        Task<byte[]> PlayUrlAsync(string callSid, string modemImei, string url, int loop);
    }
}
