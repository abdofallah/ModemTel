namespace IqraCore.Entities.Modem
{
    public class ModemATCommandData
    {
        public string Command { get; }
        public int Timeout { get; }
        public bool IsMultiLine { get; }
        private readonly TaskCompletionSource<(bool success, List<string>? response)> _completionSource;

        public ModemATCommandData(string command, int timeout, bool isMultiLine = false)
        {
            Command = command;
            Timeout = timeout;
            IsMultiLine = isMultiLine;
            _completionSource = new TaskCompletionSource<(bool success, List<string>? response)>();
        }

        public Task<(bool success, List<string>? response)> WaitForResponse() => _completionSource.Task;
        public void SetResult(bool success, List<string>? response = null) =>
            _completionSource.TrySetResult((success, response));
    }
}
