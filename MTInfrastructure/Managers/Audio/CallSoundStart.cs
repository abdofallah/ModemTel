using MTCore.Interfaces.Modem;

namespace MTInfrastructure.Managers.Audio
{
    public class CallSoundStart
    {
        public const string NotStarted = "the sound of the modem did not start within 10 seconds";
        public const string CallEnded = "the call ended before the sound started";

        private const int MaxIdleChecks = 3;
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan PauseAfterRefusal = TimeSpan.FromMilliseconds(500);

        public TimeProvider Clock { get; init; } = TimeProvider.System;
        public Func<TimeSpan, Task> Delay { get; init; } = Task.Delay;

        public async Task<string?> SendFirst(IModemManager modem, byte[] sound)
        {
            long startedAt = Clock.GetTimestamp();
            bool wasInCall = false;
            int idleChecks = 0;
            while (true)
            {
                if (modem.IsInCall) wasInCall = true;
                else if (wasInCall || (modem.RingingIncomingCall == null && ++idleChecks >= MaxIdleChecks)) return CallEnded;

                TimeSpan pause = Step;
                if (modem.IsInCall && modem.IsAudioEnabled)
                {
                    var sent = await modem.SendAudioDataAsync(sound);
                    if (sent.Success && sent.Code == null) return null;
                    pause = PauseAfterRefusal;
                }

                if (Clock.GetElapsedTime(startedAt) + pause > MaxWait) return NotStarted;
                await Delay(pause);
            }
        }
    }

    public class LostStreamStart
    {
        private readonly int _bytesPerSecond;
        private long _lostBytes;
        private bool _isFinished;

        public LostStreamStart(int sampleRate)
        {
            _bytesPerSecond = sampleRate * 2;
        }

        public string? Add(int bytes, bool isAccepted)
        {
            if (_isFinished) return null;
            if (isAccepted) return Finish();
            _lostBytes += bytes;
            return null;
        }

        public string? Finish()
        {
            if (_isFinished) return null;
            _isFinished = true;
            return _lostBytes == 0 ? null : $"The first {_lostBytes * 1000 / _bytesPerSecond} ms of sound from the app were not played, because the sound of the modem had not started";
        }
    }
}
