using Microsoft.Extensions.Logging;

namespace MTInfrastructure.Helpers
{
    public static class TaskExtensions
    {
        internal static void FireAndForget(this Task task, ILogger? logger = null)
        {
            task.ContinueWith(t =>
            {
                logger?.LogError(t.Exception, "Error in fire-and-forget task.");
            }, TaskContinuationOptions.OnlyOnFaulted);
        }
    }
}
