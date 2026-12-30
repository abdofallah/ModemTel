using MTCore.Entities.Modem;

namespace MTInfrastructure.Managers.Phone
{
    public class IncomingAnswerGuard
    {
        public required Func<Task<CallAnswerResultEnum>> Answer { get; init; }
        public required Func<Task<bool>> MarkFailed { get; init; }
        public required Func<Task> Reject { get; init; }
        public required Func<Task> Notify { get; init; }

        public async Task<CallAnswerResultEnum> Run()
        {
            var result = await Answer();
            if (result != CallAnswerResultEnum.Failed || !await MarkFailed()) return result;

            await Reject();
            await Notify();
            return result;
        }
    }
}
