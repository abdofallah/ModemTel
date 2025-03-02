namespace IqraCore.Entities.Modem.Events
{
    public class CallEventArgs : EventArgs
    {
        public string PhoneNumber { get; }
        public ModemCallStateEnum CallState { get; }
        public DateTime Timestamp { get; }

        public CallEventArgs(string phoneNumber, ModemCallStateEnum callState = ModemCallStateEnum.Ringing)
        {
            PhoneNumber = phoneNumber;
            CallState = callState;
            Timestamp = DateTime.Now;
        }
    }

    public enum ModemCallStateEnum
    {
        Ringing,
        Active,
        Ended,
        Missed,
        Failed
    }
}
