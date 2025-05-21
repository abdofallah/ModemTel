using Microsoft.Extensions.Logging;
using MTCore.Interfaces.Audio;

namespace MTInfrastructure.Managers.TTS
{
    public class DummyTtsService : ITTSService
    {
        private readonly ILogger<DummyTtsService> _logger;

        public DummyTtsService(ILogger<DummyTtsService> logger)
        {
            _logger = logger;
        }

        public async Task SpeakAsync(string callSid, string modemImei, string text, string? voice, string? language, int loop)
        {
            _logger.LogInformation($"CallSid {callSid} (Modem: {modemImei}): TTS Speak (DUMMY) - Text: '{text.Substring(0, Math.Min(text.Length, 50))}', Voice: {voice}, Lang: {language}, Loop: {loop}");

            // Simulate speaking duration
            int baseDelay = Math.Max(1000, text.Length * 80); // 80ms per char, min 1 sec
            int totalDelay = baseDelay * Math.Max(1, loop == 0 ? 1 : loop); // if loop is 0, play once for dummy

            await Task.Delay(Math.Min(totalDelay, 30000)); // Cap dummy delay at 30s
            _logger.LogInformation($"CallSid {callSid} (Modem: {modemImei}): TTS Speak (DUMMY) - Finished.");
        }
    }
}
