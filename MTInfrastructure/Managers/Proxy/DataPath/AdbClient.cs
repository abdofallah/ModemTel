using System.ComponentModel;
using System.Diagnostics;

namespace MTInfrastructure.Managers.Proxy.DataPath
{
    public interface IAdbClient
    {
        Task<(bool Success, string Output)> Run(TimeSpan timeout, CancellationToken cancellationToken, params string[] arguments);
    }

    public class AdbClient : IAdbClient
    {
        private readonly string _path;

        public AdbClient(string path)
        {
            _path = path;
        }

        public async Task<(bool Success, string Output)> Run(TimeSpan timeout, CancellationToken cancellationToken, params string[] arguments)
        {
            var info = new ProcessStartInfo(_path)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (string argument in arguments) info.ArgumentList.Add(argument);

            using var process = new Process { StartInfo = info };
            try
            {
                process.Start();
            }
            catch (Win32Exception)
            {
                return (false, "adb could not be started");
            }

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(limit.Token);
                var error = process.StandardError.ReadToEndAsync(limit.Token);
                await process.WaitForExitAsync(limit.Token);
                return (process.ExitCode == 0, await output + await error);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill();
                }
                catch (InvalidOperationException) { /* Ignore */ }
                cancellationToken.ThrowIfCancellationRequested();
                return (false, "adb timed out");
            }
        }
    }
}
