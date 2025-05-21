using Microsoft.Extensions.Logging;

namespace MTInfrastructure.Managers.Audio
{
    public class AudioPlaybackService
    {
        private readonly ILogger<AudioPlaybackService> _logger;

        public AudioPlaybackService(ILogger<AudioPlaybackService> logger)
        {
            _logger = logger;
        }

        public async Task<byte[]> PlayUrlAsync(string url)
        {
            return Array.Empty<byte>();
        }
    }
}
