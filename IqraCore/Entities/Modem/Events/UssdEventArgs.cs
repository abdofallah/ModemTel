namespace IqraCore.Entities.Modem.Events
{
    public class UssdEventArgs : EventArgs
    {
        public string Message { get; }
        public DateTime Timestamp { get; }

        public UssdEventArgs(string message)
        {
            Message = message;
            Timestamp = DateTime.UtcNow;
        }
    }
}
