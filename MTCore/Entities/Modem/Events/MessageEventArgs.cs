namespace MTCore.Entities.Modem.Events
{
    public class MessageEventArgs : EventArgs
    {
        public string PhoneNumber { get; }
        public string Message { get; }
        public DateTime Timestamp { get; }
        public string? MessageId { get; init; } = null;
        public bool IsIncomplete { get; init; } = false;
        public int PartsReceived { get; init; } = 1;
        public int PartsExpected { get; init; } = 1;
        public bool HasUnreadableText { get; init; } = false;
        public bool CanBePart { get; init; } = false;
        public bool IsFromStorage { get; init; } = false;

        public MessageEventArgs(string phoneNumber, string message)
        {
            PhoneNumber = phoneNumber;
            Message = message;
            Timestamp = DateTime.UtcNow;
        }
    }
}
