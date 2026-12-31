namespace MTCore.Entities.Modem.Manager
{
    public class ModemCommandTransaction
    {
        private readonly TaskCompletionSource<(bool success, List<List<string>> responses)> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<ModemATCommandData> _commands = new();
        private readonly List<List<string>> _responses = new();
        private readonly List<string> _failedCommands = new();

        public Guid Id { get; } = Guid.NewGuid();
        public string Name { get; }
        public bool StopOnFailure { get; set; } = true;
        public IReadOnlyList<ModemATCommandData> Commands => _commands;
        public IReadOnlyList<string> FailedCommands => _failedCommands;

        public ModemCommandTransaction(string name)
        {
            Name = name;
        }

        public ModemCommandTransaction AddCommand(ModemATCommandData atCommand)
        {
            _commands.Add(atCommand);
            return this;
        }

        public ModemCommandTransaction AddCommand(
            string command,
            List<string> expectedSuccessResponses,
            List<string> expectedFailureResponses,
            uint timeout = 1000,
            bool isMultiLine = false,
            bool disableLogging = false,
            string commandSource = "system")
        {
            var cmdData = new ModemATCommandData(
                command,
                expectedSuccessResponses,
                expectedFailureResponses,
                timeout,
                isMultiLine,
                disableLogging,
                commandSource);

            _commands.Add(cmdData);
            return this; // For method chaining
        }

        public void AddCommandResponse(bool success, List<string> response)
        {
            if (!success) _failedCommands.Add(_commands[_responses.Count].Command);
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
