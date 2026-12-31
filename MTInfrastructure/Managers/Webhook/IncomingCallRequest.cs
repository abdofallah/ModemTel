namespace MTInfrastructure.Managers.Webhook
{
    public class IncomingCallRequest
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);

        public required Func<TimeSpan, Task<WebhookPost>> Send { get; init; }
        public required Func<Task<bool>> IsRinging { get; init; }
        public Func<TimeSpan, Task> Delay { get; init; } = Task.Delay;
        public TimeProvider Clock { get; init; } = TimeProvider.System;

        public async Task<WebhookPost> Run()
        {
            long startedAt = Clock.GetTimestamp();
            var first = await Send(Limit);
            if (!first.IsUnreachable || Clock.GetElapsedTime(startedAt) + Pause >= Limit) return first;

            await Delay(Pause);
            var rest = Limit - Clock.GetElapsedTime(startedAt);
            return rest > TimeSpan.Zero && await IsRinging() ? await Send(rest) : first;
        }
    }
}
