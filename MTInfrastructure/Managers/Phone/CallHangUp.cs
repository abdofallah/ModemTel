using MTCore.Entities.Phone.Call;

namespace MTInfrastructure.Managers.Phone
{
    public class CallHangUp
    {
        private const int Attempts = 3;
        private const int AnswerChecks = 10;

        private static readonly CallStatusEnum[] Unanswered = { CallStatusEnum.Queued, CallStatusEnum.RingingIncoming, CallStatusEnum.RingingOutgoing };
        private static readonly CallStatusEnum[] Answered = { CallStatusEnum.CallInProgress };
        private static readonly CallStatusEnum[] ReportedByModem = { CallStatusEnum.MissedCallIncoming, CallStatusEnum.BusyOutgoing, CallStatusEnum.NoAnswerOutgoing };

        public required Func<Task<CallSessionData?>> LoadCall { get; init; }
        public required Func<bool> IsInCall { get; init; }
        public required Func<Task<bool>> EndRinging { get; init; }
        public required Func<Task<bool>> EndActive { get; init; }
        public required Func<CallSessionData, IReadOnlyCollection<CallStatusEnum>, Task<bool>> Store { get; init; }
        public required Func<Task> CloseStream { get; init; }
        public required Func<CallSessionData, Task> NotifyCanceled { get; init; }
        public required Func<CallSessionData, Task> NotifyEnded { get; init; }
        public TimeSpan StepDelay { get; init; } = TimeSpan.FromMilliseconds(100);

        public async Task<bool> Run(CallSessionData call)
        {
            if (call.Status == CallStatusEnum.CallInProgress)
            {
                if (!await EndActive()) return false;
                await FinishAnswered(call);
                return true;
            }

            bool mayBeAnswered = IsInCall();
            if (!await EndUnanswered()) return false;
            if (mayBeAnswered || IsInCall()) await WaitForStoredAnswer();

            call.Status = CallStatusEnum.Canceled;
            call.EndTime = DateTime.UtcNow;
            if (await Store(call, Unanswered))
            {
                await CloseStream();
                await NotifyCanceled(call);
                return true;
            }

            var stored = await LoadCall();
            if (stored?.Status == CallStatusEnum.CallInProgress) await FinishAnswered(stored);
            else await Store(call, ReportedByModem);
            return true;
        }

        private async Task<bool> EndUnanswered()
        {
            for (int attempt = 0; attempt < Attempts; attempt++)
            {
                if (attempt > 0) await Task.Delay(StepDelay);
                if (await EndRinging() || (IsInCall() && await EndActive())) return true;

                var stored = await LoadCall();
                if (stored == null || (!Unanswered.Contains(stored.Status) && !Answered.Contains(stored.Status))) return false;
            }
            return false;
        }

        private async Task WaitForStoredAnswer()
        {
            for (int check = 0; check < AnswerChecks; check++)
            {
                var stored = await LoadCall();
                if (stored == null || !Unanswered.Contains(stored.Status)) return;
                await Task.Delay(StepDelay);
            }
        }

        private async Task FinishAnswered(CallSessionData call)
        {
            call.Status = CallStatusEnum.CallEndedByCallee;
            call.EndTime = DateTime.UtcNow;
            if (call.AnsweredTime.HasValue) call.DurationSeconds = (int)(call.EndTime.Value - call.AnsweredTime.Value).TotalSeconds;
            if (!await Store(call, Answered)) return;

            await CloseStream();
            await NotifyEnded(call);
        }
    }
}
