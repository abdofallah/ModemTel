namespace IqraCore.Entities.Modem.Events
{
    public class NetworkEventArgs : EventArgs
    {
        public string Operator { get; }
        public int SignalStrength { get; }
        public DateTime Timestamp { get; }

        public NetworkEventArgs(string @operator, int signalStrength)
        {
            Operator = @operator;
            SignalStrength = signalStrength;
            Timestamp = DateTime.UtcNow;
        }
    }
}
