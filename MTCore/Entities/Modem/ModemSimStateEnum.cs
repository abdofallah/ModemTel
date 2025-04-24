namespace MTCore.Entities.Modem
{
    public enum ModemSimStateEnum
    {
        Unknown = 0,
        Initializing = 1,
        Ready = 2,
        NotInserted = 3,
        PinRequired = 4,
        PukRequired = 5,
        Error = 6
    }
}
