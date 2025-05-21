namespace MTCore.Interfaces.Audio
{
    public interface IAudioPlaybackService
    {
        Task PlayUrlAsync(string callSid, string modemImei, string url, int loop);
    }
}
