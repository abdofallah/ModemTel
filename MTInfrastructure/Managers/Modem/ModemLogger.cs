using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem.Manager;
using MTInfrastructure.Repositories.Modem;
using Microsoft.Extensions.Logging;
using MTCore.Interfaces.Modem;

namespace MTInfrastructure.Managers.Modem
{
    public class ModemLogger : IModemLogger
    {
        private readonly ILogger _logger;
        private readonly ModemLogsRepository _logsRepository;
        private readonly string _imei;

        public ModemLogger(ILogger logger, ModemLogsRepository logsRepository, string imei)
        {
            _logger = logger;
            _logsRepository = logsRepository;
            _imei = imei;
        }

        public async Task LogEvent(ModemLogTypeEnum type, string message, ModemATCommandData? relatedCommand = null, bool isUserGenerated = false)
        {
            if (string.IsNullOrWhiteSpace(_imei)) return;
            if (relatedCommand != null && relatedCommand.DisableLogging) return;

            try
            {
                var log = new ModemLogData
                {
                    Id = Guid.NewGuid().ToString() + DateTime.UtcNow.Ticks.ToString(),
                    ModemIMEI = _imei,
                    Type = type,
                    Message = message,
                    Timestamp = DateTime.UtcNow,
                    RelatedCommand = relatedCommand?.Command ?? "SYSTEM",
                    IsUserGenerated = isUserGenerated
                };

                await _logsRepository.InsertLog(log);

                // Also log to system logger
                LogToSystemLogger(type, message);
            }
            catch (Exception ex)
            {
                // Fallback to system logger if repository logging fails
                _logger.LogError(ex, $"Failed to log modem event: {message}");
            }
        }

        private void LogToSystemLogger(ModemLogTypeEnum type, string message)
        {
            switch (type)
            {
                case ModemLogTypeEnum.Error:
                    _logger.LogError($"Modem {_imei}: {message}");
                    break;
                case ModemLogTypeEnum.Warning:
                    _logger.LogWarning($"Modem {_imei}: {message}");
                    break;
                case ModemLogTypeEnum.Information:
                case ModemLogTypeEnum.ATCommand:
                case ModemLogTypeEnum.ATResponseSuccess:
                    // todo disabled info logging, enable if only user wants
                    //_logger.LogInformation($"Modem {_imei}: {message}");
                    break;
                default:
                    _logger.LogDebug($"Modem {_imei}: {message}");
                    break;
            }
        }
    }
}
