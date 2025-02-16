namespace IqraCore.Entities.Modem.Events
{
    public class CallEventArgs : EventArgs
    {
        public string PhoneNumber { get; }
        public DateTime Timestamp { get; }

        public CallEventArgs(string phoneNumber)
        {
            PhoneNumber = phoneNumber;
            Timestamp = DateTime.UtcNow;
        }
    }
}
