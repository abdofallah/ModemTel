namespace IqraCore.Entities.Modem.Events
{
    public class DtmfEventArgs : EventArgs
    {
        public string Digit { get; }
        public DateTime Timestamp { get; }

        public DtmfEventArgs(string digit)
        {
            Digit = digit;
            Timestamp = DateTime.UtcNow;
        }
    }
}
