namespace IqraCore.Entities.Modem.Manager
{
    public class ModemCommandTransaction
    {
        private readonly TaskCompletionSource<(bool success, List<List<string>> responses)> _tcs = new();
        private readonly List<ModemATCommandData> _commands = new();
        private readonly List<List<string>> _responses = new();

        public Guid Id { get; } = Guid.NewGuid();
        public string Name { get; }
        public bool StopOnFailure { get; set; } = true;
        public IReadOnlyList<ModemATCommandData> Commands => _commands;

        public ModemCommandTransaction(string name)
        {
            Name = name;
        }

        public ModemCommandTransaction AddCommand(
            string command,
            uint timeout = 1000,
            bool isMultiLine = false,
            bool disableLogging = false,
            string commandSource = "system",
            bool waitForUnsolicitedResponse = false)
        {
            var cmdData = new ModemATCommandData(
                command,
                timeout,
                isMultiLine,
                disableLogging,
                commandSource,
                waitForUnsolicitedResponse);

            _commands.Add(cmdData);
            return this; // For method chaining
        }

        public void AddCommandResponse(bool success, List<string> response)
        {
            _responses.Add(response);

            // If any command failed and we're set to stop on failure, complete the transaction
            if (!success && StopOnFailure)
            {
                SetResult(false);
            }
        }

        public void SetResult(bool success)
        {
            _tcs.TrySetResult((success, _responses));
        }

        public Task<(bool success, List<List<string>> responses)> WaitForCompletion()
        {
            return _tcs.Task;
        }
    }
}
