namespace MTCore.Entities.Modem.Log
{
    public enum ModemLogTypeEnum
    {
        Information,
        Warning,
        Error,
        ATCommand,
        ATResponseSuccess,
        ATResponseFailed,
        UserInput,
        USSDCommand,
        USSDResponse,
        Unsolicited
    }
}
