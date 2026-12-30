using MTCore.Entities.Phone.Call;

namespace MTInfrastructure.Managers.Phone
{
    public class OutgoingStreamGuard
    {
        public required Func<Task<bool>> OpenStream { get; init; }
        public required Func<Task<CallSessionData?>> LoadCall { get; init; }
        public required Func<CallSessionData, Task<bool>> MarkFailed { get; init; }
        public required Func<Task> HangUp { get; init; }
        public required Func<CallSessionData, Task> Notify { get; init; }

        public async Task<bool> Run(IReadOnlyCollection<CallStatusEnum> activeStatuses)
        {
            if (await OpenStream()) return true;

            var call = await LoadCall();
            if (call == null || !activeStatuses.Contains(call.Status)) return false;

            call.Status = CallStatusEnum.Failed;
            call.EndTime = DateTime.UtcNow;
            if (call.AnsweredTime.HasValue) call.DurationSeconds = (int)(call.EndTime.Value - call.AnsweredTime.Value).TotalSeconds;
            if (!await MarkFailed(call)) return false;

            await HangUp();
            await Notify(call);
            return false;
        }
    }
}
