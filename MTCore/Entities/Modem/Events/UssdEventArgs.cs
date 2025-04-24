namespace MTCore.Entities.Modem.Events
{
    public class UssdEventArgs : EventArgs
    {
        public string Message { get; }
        public DateTime Timestamp { get; }
        public bool IsSessionActive { get; }

        public UssdEventArgs(string message, bool sessionActive)
        {
            Message = message;
            Timestamp = DateTime.UtcNow;
            IsSessionActive = sessionActive;
        }
    }
}
