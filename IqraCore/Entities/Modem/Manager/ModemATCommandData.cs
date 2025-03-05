namespace IqraCore.Entities.Modem.Manager
{
    public class ModemATCommandData
    {
        private TaskCompletionSource<(bool success, List<string> response)> _tcs;

        public string Command { get; }
        public uint Timeout { get; }
        public bool IsMultiLine { get; }
        public bool DisableLogging { get; }
        public string CommandSource { get; }
        public bool WaitForUnsolicitedResponse { get; }

        public ModemATCommandData(
            string command,
            uint timeout = 1000,
            bool isMultiLine = false,
            bool disableLogging = false,
            string commandSource = "system",
            bool waitForUnsolicitedResponse = false)
        {
            Command = command;
            Timeout = timeout;
            IsMultiLine = isMultiLine;
            DisableLogging = disableLogging;
            CommandSource = commandSource;
            WaitForUnsolicitedResponse = waitForUnsolicitedResponse;
            _tcs = new TaskCompletionSource<(bool success, List<string> response)>();
        }

        public void SetResult(bool success, List<string>? response = null)
        {
            _tcs.TrySetResult((success, response ?? new List<string>()));
        }

        public Task<(bool success, List<string> response)> WaitForResponse()
        {
            return _tcs.Task;
        }
    }
}
