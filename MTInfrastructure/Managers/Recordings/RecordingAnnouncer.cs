using MTCore.Entities.PhoneNumber;
using MTCore.Interfaces.Audio;
using MTCore.Interfaces.Modem;
using System.Collections.Concurrent;

namespace MTInfrastructure.Managers.Recordings
{
    public class RecordingAnnouncer
    {
        public const string NoSpeech = "no speech could be made. Check that the voice is installed";
        public const string NoSound = "the modem did not accept the sound";
        public const string CallEnded = "the call ended before it was finished";

        private const int MaxCachedSpeeches = 20;
        private const int SoundWaitSteps = 50;
        private static readonly TimeSpan SoundWaitStep = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan PieceLength = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan PauseAfterSpeech = TimeSpan.FromMilliseconds(500);

        private readonly ITTSService _ttsService;
        private readonly ConcurrentDictionary<(string Text, string? Voice, int SampleRate, int Bits), Task<byte[]>> _speeches = new ConcurrentDictionary<(string, string?, int, int), Task<byte[]>>();

        public RecordingAnnouncer(ITTSService ttsService)
        {
            _ttsService = ttsService;
        }

        public TimeSpan SpeechTimeout { get; init; } = TimeSpan.FromSeconds(10);
        public Func<TimeSpan, Task> Delay { get; init; } = Task.Delay;

        public void Prepare(IModemManager modemManager, RecordingAnnouncementData announcement)
        {
            _ = GetSpeech(modemManager, announcement);
        }

        public async Task<string?> SpeakAsync(IModemManager modemManager, RecordingAnnouncementData announcement, Task callEnd)
        {
            byte[] speech = await GetSpeech(modemManager, announcement);
            if (speech.Length == 0) return NoSpeech;

            for (int i = 0; i < SoundWaitSteps && !modemManager.IsAudioEnabled && !callEnd.IsCompleted; i++) await Delay(SoundWaitStep);

            int bytesPerSecond = modemManager.AudioSampleRate * modemManager.AudioBitsPerSample / 8;
            TimeSpan waited = TimeSpan.Zero;
            for (int offset = 0; offset < speech.Length; offset += bytesPerSecond)
            {
                if (offset > bytesPerSecond)
                {
                    await Task.WhenAny(Delay(PieceLength), callEnd);
                    waited += PieceLength;
                }
                if (callEnd.IsCompleted) return CallEnded;

                var sent = await modemManager.SendAudioDataAsync(speech.AsSpan(offset, Math.Min(bytesPerSecond, speech.Length - offset)).ToArray());
                if (!sent.Success || sent.Code != null) return modemManager.IsInCall ? NoSound : CallEnded;
            }

            await Task.WhenAny(Delay(TimeSpan.FromSeconds((double)speech.Length / bytesPerSecond) - waited + PauseAfterSpeech), callEnd);
            return callEnd.IsCompleted || !modemManager.IsInCall ? CallEnded : null;
        }

        private async Task<byte[]> GetSpeech(IModemManager modemManager, RecordingAnnouncementData announcement)
        {
            var key = (announcement.Text, announcement.Voice, modemManager.AudioSampleRate, modemManager.AudioBitsPerSample);
            if (_speeches.Count >= MaxCachedSpeeches && !_speeches.ContainsKey(key)) _speeches.Clear();

            var speech = _speeches.GetOrAdd(key, k => Task.Run(() => _ttsService.SpeakAsync(k.Text, k.SampleRate, k.Bits, k.Voice, null)));
            try
            {
                byte[] data = await speech.WaitAsync(SpeechTimeout);
                if (data.Length == 0) _speeches.TryRemove(key, out _);
                return data;
            }
            catch (Exception)
            {
                if (speech.IsCompleted) _speeches.TryRemove(key, out _);
                return Array.Empty<byte>();
            }
        }
    }
}
