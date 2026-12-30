namespace MTCore.Entities.Modem.Events
{
    public class CallEventArgs : EventArgs
    {
        public const string HiddenNumber = "anonymous";

        public string PhoneNumber { get; }
        public ModemCallStateEnum CallState { get; }
        public DateTime Timestamp { get; }
        public bool IsOutgoingCall { get;  }

        public CallEventArgs(string phoneNumber, ModemCallStateEnum callState = ModemCallStateEnum.Ringing, bool isOutgoingCall = false)
        {
            PhoneNumber = phoneNumber;
            CallState = callState;
            Timestamp = DateTime.Now;
            IsOutgoingCall = isOutgoingCall;
        }
    }

    public enum ModemCallStateEnum
    {
        Ringing,
        Active,
        Ended,
        Missed,
        Busy,
        Failed
    }
}
