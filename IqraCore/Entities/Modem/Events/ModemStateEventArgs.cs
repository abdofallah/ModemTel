namespace IqraCore.Entities.Modem.Events
{
    public class ModemStateEventArgs : EventArgs
    {
        public ModemStateEnum State { get; }
        public DateTime Timestamp { get; }

        public ModemStateEventArgs(ModemStateEnum state)
        {
            State = state;
            Timestamp = DateTime.UtcNow;
        }
    }
}
