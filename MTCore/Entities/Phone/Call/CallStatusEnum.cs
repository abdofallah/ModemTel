namespace MTCore.Entities.Phone.Call
{
    public enum CallStatusEnum
    {
        Unknown,
        Failed,
        Queued,
        CallInProgress,
        Canceled,

        RingingIncoming,
        MissedCallIncoming,

        RingingOutgoing,
        BusyOutgoing,
        NoAnswerOutgoing,  

        CallEndedByCaller,
        CallEndedByCallee
    }
}
