namespace IqraCore.Entities.Phone.Call
{
    public enum CallStatusEnum
    {
        Failed,
        Queued,
        InProgress,
        Completed,
        Canceled,

        RingingIncoming,
        MissedCallIncoming,

        RingingOutgoing,
        BusyOutgoing,
        NoAnswerOutgoing,  
    }
}
