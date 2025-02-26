namespace IqraCore.Entities.Webhook
{
    public enum WebhookEventTypeEnum
    {
        CallIncoming,
        CallAnswered,
        CallEnded,
        CallMissed,
        MessageReceived,
        MessageSent,
        MessageFailed,
        NumberStatusChanged,
        SystemError
    }
}
