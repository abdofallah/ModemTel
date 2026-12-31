using MTCore.Entities.Helpers;
using MTCore.Entities.User;
using MTCore.Models.App;
using MTCore.Models.App.Authentication;
using MTInfrastructure.Managers.App;
using MTInfrastructure.Managers.User;
using Microsoft.AspNetCore.Mvc;

namespace ModemTelApp.Controllers
{
    public class AppController : Controller
    {
        private readonly AppManager _appManager;
        private readonly UserManager _userManager;
        private readonly TelemetryManager _telemetryManager;

        public AppController(AppManager appManager, UserManager userManager, TelemetryManager telemetryManager)
        {
            _appManager = appManager;
            _userManager = userManager;
            _telemetryManager = telemetryManager;
        }

        [HttpPost("/install")]
        public async Task<FunctionReturnResult<object?>> Install([FromBody] InstallModel model)
        {
            var result = new FunctionReturnResult<object?>();

            var appInformationData = _appManager.GetAppInformationData();
            if (appInformationData == null)
            {
                result.Code = "AppController:Install:1";
                result.Message = "Unexpected: App information data not found, it should have been initalized at app start.";
                return result;
            }

            if (appInformationData.IsInitalized)
            {
                result.Code = "AppController:Install:2";
                result.Message = "Unexpected: App is already intalized.";
                return result;
            }

            if (!TryValidateModel(model))
            {
                result.Code = "AppController:Install:3";
                result.Message = "Invalid installation data provided.";
                return result;
            }

            if (string.IsNullOrWhiteSpace(model.FirstName))
            {
                result.Code = "AppController:Install:4";
                result.Message = "First name cannot be empty.";
                return result;
            }

            if (string.IsNullOrWhiteSpace(model.LastName))
            {
                result.Code = "AppController:Install:5";
                result.Message = "Last name cannot be empty.";
                return result;
            }

            if (string.IsNullOrWhiteSpace(model.Email))
            {
                result.Code = "AppController:Install:6";
                result.Message = "Email cannot be empty.";
                return result;
            }

            if (string.IsNullOrWhiteSpace(model.Password))
            {
                result.Code = "AppController:Install:7";
                result.Message = "Password cannot be empty.";
                return result;
            }

            // Create user
            var registerModel = new RegisterModel
            {
                FirstName = model.FirstName,
                LastName = model.LastName,
                Email = model.Email,
                Password = model.Password
            };

            UserData? user = await _userManager.RegisterUser(registerModel);
            if (user == null)
            {
                result.Code = "AppController:Install:8";
                result.Message = "Failed to create user.";
                return result;
            }

            bool setAdminUserResult = await _userManager.SetUserAsAdmin(user.Email);
            if (!setAdminUserResult)
            {
                result.Code = "AppController:Install:9";
                result.Message = "Failed to set user as admin.";
                return result;
            }

            // Update app information
            appInformationData.IsInitalized = true;
            appInformationData.ShareTelemetry = model.ShareTelemetry;
            appInformationData.TelemetryChosenAt = DateTime.UtcNow;

            bool updateSuccess = await _appManager.UpdateAppInformation(appInformationData);
            if (!updateSuccess)
            {
                result.Code = "AppController:Install:10";
                result.Message = "Failed to update app information.";
                return result;
            }

            _ = _telemetryManager.SendInstalled();

            result.Success = true;
            return result;
        }
    }
}
