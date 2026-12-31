using MTCore.Entities.Helpers;
using MTCore.Models.Api;
using MTCore.Models.App;
using MTInfrastructure.Managers.Api;
using MTInfrastructure.Managers.App;
using Microsoft.AspNetCore.Mvc;

namespace ModemTelApp.Controllers.App.User
{
    public class AppUserSettingsController : DashboardControllerBase
    {
        private readonly ApiKeyManager _apiKeyManager;
        private readonly AppSettingsManager _appSettingsManager;
        private readonly NotificationManager _notificationManager;
        private readonly TelemetryManager _telemetryManager;

        public AppUserSettingsController(ApiKeyManager apiKeyManager, AppSettingsManager appSettingsManager, NotificationManager notificationManager, TelemetryManager telemetryManager)
        {
            _apiKeyManager = apiKeyManager;
            _appSettingsManager = appSettingsManager;
            _notificationManager = notificationManager;
            _telemetryManager = telemetryManager;
        }

        [HttpGet("/app/settings")]
        public async Task<FunctionReturnResult<AppSettingsModel>> GetSettings()
        {
            return await _appSettingsManager.GetSettings();
        }

        [HttpPut("/app/settings")]
        public async Task<FunctionReturnResult<AppSettingsModel>> SaveSettings([FromBody] AppSettingsModel model)
        {
            return await _appSettingsManager.SaveSettings(model);
        }

        [HttpGet("/app/settings/telemetry")]
        public FunctionReturnResult<TelemetryModel> GetTelemetry()
        {
            return _telemetryManager.GetSettings();
        }

        [HttpPut("/app/settings/telemetry")]
        public async Task<FunctionReturnResult<TelemetryModel>> SaveTelemetry([FromBody] TelemetrySaveModel model)
        {
            return await _telemetryManager.SaveSettings(model);
        }

        [HttpPost("/app/settings/notifications/test")]
        public async Task<FunctionReturnResult> SendTestNotification([FromBody] NotificationTestModel model)
        {
            return await _notificationManager.SendTest(model.Channel);
        }

        [HttpGet("/app/api-keys")]
        public async Task<FunctionReturnResult<List<ApiKeyResponseModel>>> GetApiKeys()
        {
            // todo returning all api keys as admin
            return await _apiKeyManager.GetApiKeys(null);
        }

        [HttpPost("/app/api-keys")]
        public async Task<FunctionReturnResult<ApiKeyResponseModel>> CreateApiKey([FromBody] ApiKeyCreateModel model)
        {
            var result = new FunctionReturnResult<ApiKeyResponseModel>();

            // Validate model
            if (string.IsNullOrWhiteSpace(model.Name))
            {
                result.Code = "CreateApiKey:5";
                result.Message = "API key name is required";
                return result;
            }

            // Create the API key
            return await _apiKeyManager.CreateApiKey(CurrentUser.Email, model);
        }

        [HttpPut("/app/api-keys/{id}")]
        public async Task<FunctionReturnResult<ApiKeyResponseModel>> UpdateApiKey(string id, [FromBody] ApiKeyCreateModel model)
        {
            return await _apiKeyManager.UpdateApiKey(CurrentUser.Email, id, model);
        }

        [HttpDelete("/app/api-keys/{id}")]
        public async Task<FunctionReturnResult<bool>> DeleteApiKey(string id)
        {
            return await _apiKeyManager.DeleteApiKey(CurrentUser.Email, id);
        }
    }
}
