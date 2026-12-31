namespace MTCore.Entities.Modem.Manager
{
    public class ModemATCommandData
    {
        private TaskCompletionSource<(bool success, List<string> response)> _tcs;
        private volatile bool _isAborted;

        public string Command { get; }
        public List<string> ExpectedSuccessResponses { get; set; }
        public List<string> ExpectedFailureResponses { get; set; }
        public uint Timeout { get; }
        public bool IsMultiLine { get; }
        public bool DisableLogging { get; }
        public string CommandSource { get; }
        public string? Payload { get; set; } = null;
        public bool HasTotalTimeout { get; set; } = false;
        public bool IsSentOnce { get; set; } = false;
        public bool IsPrivate { get; set; } = false;
        public bool IsAborted => _isAborted;

        public ModemATCommandData(
            string command,
            List<string> expectedSuccessResponses,
            List<string> expectedFailureResponses,
            uint timeout = 1000,
            bool isMultiLine = false,
            bool disableLogging = false,
            string commandSource = "system")
        {
            Command = command;
            ExpectedSuccessResponses = expectedSuccessResponses;
            ExpectedFailureResponses = expectedFailureResponses;
            Timeout = timeout;
            IsMultiLine = isMultiLine;
            DisableLogging = disableLogging;
            CommandSource = commandSource;
            _tcs = new TaskCompletionSource<(bool success, List<string> response)>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void Abort()
        {
            _isAborted = true;
        }

        public void SetResult(bool success, List<string>? response = null)
        {
            _tcs.TrySetResult((success, response ?? new List<string>()));
        }

        public Task<(bool success, List<string> response)> WaitForResponse()
        {
            return _tcs.Task;
        }

        public void ResetResult()
        {
            if (!_tcs.Task.IsCompleted && !_tcs.Task.IsCanceled && !_tcs.Task.IsFaulted) return;
            _tcs = new TaskCompletionSource<(bool success, List<string> response)>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
