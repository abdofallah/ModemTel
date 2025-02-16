namespace IqraCore.Entities.Modem.Events
{
    public class MessageEventArgs : EventArgs
    {
        public string PhoneNumber { get; }
        public string Message { get; }
        public DateTime Timestamp { get; }

        public MessageEventArgs(string phoneNumber, string message)
        {
            PhoneNumber = phoneNumber;
            Message = message;
            Timestamp = DateTime.UtcNow;
        }
    }
}
