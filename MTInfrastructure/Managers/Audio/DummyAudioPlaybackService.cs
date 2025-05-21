using Microsoft.Extensions.Logging;
using MTCore.Interfaces.Audio;

namespace MTInfrastructure.Managers.Audio
{
    public class DummyAudioPlaybackService : IAudioPlaybackService
    {
        private readonly ILogger<DummyAudioPlaybackService> _logger;

        public DummyAudioPlaybackService(ILogger<DummyAudioPlaybackService> logger)
        {
            _logger = logger;
        }

        public async Task PlayUrlAsync(string callSid, string modemImei, string url, int loop)
        {
            _logger.LogInformation($"CallSid {callSid} (Modem: {modemImei}): Audio Play (DUMMY) - URL: '{url}', Loop: {loop}");

            // Simulate playback duration
            int baseDelay = 5000; // 5 seconds per play
            int totalDelay = baseDelay * Math.Max(1, loop == 0 ? 1 : loop);

            await Task.Delay(Math.Min(totalDelay, 60000)); // Cap dummy delay at 60s
            _logger.LogInformation($"CallSid {callSid} (Modem: {modemImei}): Audio Play (DUMMY) - Finished.");
        }
    }
}
