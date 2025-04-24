using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem.Manager;

namespace MTCore.Interfaces.Modem
{
    public interface IModemLogger
    {
        Task LogEvent(ModemLogTypeEnum type, string message, ModemATCommandData? relatedCommand = null, bool isUserGenerated = false);
    }
}
