using Microsoft.Extensions.Logging;

namespace MTInfrastructure.Managers.Audio
{
    public class DefaultVoiceChange
    {
        public const string Step = "DefaultVoiceLjspeech";
        public const string NoticeType = "voice.default_changed";

        private readonly ILogger _logger;

        public DefaultVoiceChange(ILogger logger)
        {
            _logger = logger;
        }

        public required Func<Task<bool>> IsDone { get; init; }
        public required Func<Task> SaveDone { get; init; }
        public required Func<Task<List<string>>> GetNumbersWithDefaultVoice { get; init; }
        public required Func<string, Task> Notify { get; init; }

        public async Task Run(ICollection<string> installed, string? voice, string? language, bool isExistingInstallation)
        {
            try
            {
                if (await IsDone()) return;
                if (isExistingInstallation && voice == PiperTTSService.DefaultVoice)
                {
                    string? before = PiperTTSService.SelectVoice(installed, null, null, PiperTTSService.FormerDefaultVoice, language);
                    string? now = PiperTTSService.SelectVoice(installed, null, null, voice, language);
                    if (before != null && now != null) await Notify(Describe(before, now, await GetNumbersWithDefaultVoice()));
                }
                await SaveDone();
            }
            catch (Exception ex)
            {
                _logger.LogError($"The notice about the new default voice could not be created ({ex.GetType().Name}). It is tried again at the next start.");
            }
        }

        public static string Describe(string before, string now, List<string> numbers)
        {
            const string reason = "The former default voice was made from recordings that may not be used commercially, according to its model card.";
            string affected = numbers.Count == 0 ? string.Empty : $" Announcements that use the default voice: {string.Join(", ", numbers)}.";
            return before == now
                ? $"ModemTel has a new default voice, {PiperTTSService.DefaultVoice}, but it is not installed. {before} is still used, so nothing changes for now. {reason}{affected}"
                : $"The default voice is now {now} instead of {before}. {reason} Voices that were chosen for a number or by an app do not change.{affected}";
        }
    }
}