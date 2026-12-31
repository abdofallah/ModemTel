using Microsoft.Extensions.Logging;
using MTCore.Entities.App;
using MTCore.Entities.Helpers;
using MTCore.Models.App;
using MTInfrastructure.Helpers;
using MTInfrastructure.Repositories.App;

namespace MTInfrastructure.Managers.App
{
    public class AppSettingsManager
    {
        public const int MaxEmails = 10;
        private const int MaxRetentionDays = 3650;

        private readonly AppRepository _appRepository;
        private readonly SmtpEmailService _emailService;
        private readonly ILogger<AppSettingsManager> _logger;

        public AppSettingsManager(AppRepository appRepository, SmtpEmailService emailService, ILogger<AppSettingsManager> logger)
        {
            _appRepository = appRepository;
            _emailService = emailService;
            _logger = logger;
        }

        public Task<AppSettingsData> GetSettingsData()
        {
            return _appRepository.GetAppSettingsData();
        }

        public async Task<FunctionReturnResult<AppSettingsModel>> GetSettings()
        {
            var result = new FunctionReturnResult<AppSettingsModel>();
            try
            {
                result.Data = MapToModel(await _appRepository.GetAppSettingsData());
                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading settings");
                result.Code = "GetSettings:FAILED";
                result.Message = "Could not read the settings";
                return result;
            }
        }

        public async Task<FunctionReturnResult<AppSettingsModel>> SaveSettings(AppSettingsModel model)
        {
            var result = new FunctionReturnResult<AppSettingsModel>();

            if (model.ModemLogRetentionDays < 0 || model.ModemLogRetentionDays > MaxRetentionDays)
            {
                result.Code = "SaveSettings:INVALID_RETENTION";
                result.Message = $"Keep logs for 1 to {MaxRetentionDays} days, or turn deletion off";
                return result;
            }

            if (model.RecordingRetentionDays < 0 || model.RecordingRetentionDays > MaxRetentionDays)
            {
                result.Code = "SaveSettings:INVALID_RECORDING_RETENTION";
                result.Message = $"Keep recordings for 1 to {MaxRetentionDays} days, or enter 0 to keep them";
                return result;
            }

            if (!string.IsNullOrWhiteSpace(model.NotificationWebhookUrl) && !HttpUrl.IsValid(model.NotificationWebhookUrl))
            {
                result.Code = "SaveSettings:INVALID_WEBHOOK";
                result.Message = "The webhook must be an http or https URL";
                return result;
            }

            var emails = NormalizeEmails(model.NotificationEmails);
            if (emails == null)
            {
                result.Code = "SaveSettings:INVALID_EMAILS";
                result.Message = $"Enter up to {MaxEmails} valid email addresses";
                return result;
            }

            try
            {
                int? recordingRetentionDays = model.RecordingRetentionDays ?? (await _appRepository.GetAppSettingsData()).RecordingRetentionDays;
                var settings = new AppSettingsData
                {
                    RecordingRetentionDays = recordingRetentionDays > 0 ? recordingRetentionDays : null,
                    ModemLogRetentionDays = model.ModemLogRetentionDays > 0 ? model.ModemLogRetentionDays : null,
                    NotificationWebhookUrl = string.IsNullOrWhiteSpace(model.NotificationWebhookUrl) ? null : model.NotificationWebhookUrl.Trim(),
                    NotificationEmails = emails
                };

                if (!await _appRepository.SaveAppSettingsData(settings))
                {
                    result.Code = "SaveSettings:FAILED";
                    result.Message = "Could not save the settings";
                    return result;
                }

                result.Success = true;
                result.Data = MapToModel(settings);
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving settings");
                result.Code = "SaveSettings:FAILED";
                result.Message = "Could not save the settings";
                return result;
            }
        }

        public static List<string>? NormalizeEmails(List<string>? emails)
        {
            var normalized = (emails ?? new List<string>())
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .Select(e => e.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            return normalized.Count <= MaxEmails && normalized.All(SmtpEmailService.IsValidAddress) ? normalized : null;
        }

        private AppSettingsModel MapToModel(AppSettingsData settings)
        {
            return new AppSettingsModel
            {
                ModemLogRetentionDays = settings.ModemLogRetentionDays,
                RecordingRetentionDays = settings.RecordingRetentionDays ?? 0,
                NotificationWebhookUrl = settings.NotificationWebhookUrl,
                NotificationEmails = settings.NotificationEmails,
                IsEmailAvailable = _emailService.IsAvailable
            };
        }
    }
}
