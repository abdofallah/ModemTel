using IqraCore.Entities.Helpers;
using IqraCore.Entities.User;
using IqraCore.Models.Api;
using IqraInfrastructure.Managers.Api;
using IqraInfrastructure.Managers.User;
using Microsoft.AspNetCore.Mvc;

namespace IqraPhysicalNumberApp.Controllers.App.User
{
    public class AppUserSettingsController : Controller
    {
        private readonly UserManager _userManager;
        private readonly ApiKeyManager _apiKeyManager;

        public AppUserSettingsController(UserManager userManager, ApiKeyManager apiKeyManager)
        {
            _userManager = userManager;
            _apiKeyManager = apiKeyManager;
        }

        [HttpGet("/app/api-keys")]
        public async Task<FunctionReturnResult<List<ApiKeyResponseModel>>> GetApiKeys()
        {
            var result = new FunctionReturnResult<List<ApiKeyResponseModel>>();

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                result.Code = "GetApiKeys:1";
                result.Message = "Invalid session data";
                return result;
            }

            if (!await _userManager.ValidateSession(userEmail, sessionId, authKey))
            {
                result.Code = "GetApiKeys:2";
                result.Message = "Session validation failed";
                return result;
            }

            UserData? user = await _userManager.GetUserByEmail(userEmail);
            if (user == null)
            {
                result.Code = "GetApiKeys:3";
                result.Message = "User not found";
                return result;
            }

            if (!user.Permissions.IsAdmin)
            {
                result.Code = "GetApiKeys:4";
                result.Message = "User is not an admin";
                return result;
            }

            // todo returning all api keys as admin
            return await _apiKeyManager.GetApiKeys(null);
        }

        [HttpPost("/app/api-keys")]
        public async Task<FunctionReturnResult<ApiKeyResponseModel>> CreateApiKey([FromBody] ApiKeyCreateModel model)
        {
            var result = new FunctionReturnResult<ApiKeyResponseModel>();

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                result.Code = "CreateApiKey:1";
                result.Message = "Invalid session data";
                return result;
            }

            if (!await _userManager.ValidateSession(userEmail, sessionId, authKey))
            {
                result.Code = "CreateApiKey:2";
                result.Message = "Session validation failed";
                return result;
            }

            UserData? user = await _userManager.GetUserByEmail(userEmail);
            if (user == null)
            {
                result.Code = "CreateApiKey:3";
                result.Message = "User not found";
                return result;
            }

            if (!user.Permissions.IsAdmin)
            {
                result.Code = "CreateApiKey:4";
                result.Message = "User is not an admin";
                return result;
            }

            // Validate model
            if (string.IsNullOrWhiteSpace(model.Name))
            {
                result.Code = "CreateApiKey:5";
                result.Message = "API key name is required";
                return result;
            }

            // Create the API key
            return await _apiKeyManager.CreateApiKey(user.Email, model);
        }

        [HttpDelete("/app/api-keys/{id}")]
        public async Task<FunctionReturnResult<bool>> DeleteApiKey(string id)
        {
            var result = new FunctionReturnResult<bool>();

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                result.Code = "DeleteApiKey:1";
                result.Message = "Invalid session data";
                return result;
            }

            if (!await _userManager.ValidateSession(userEmail, sessionId, authKey))
            {
                result.Code = "DeleteApiKey:2";
                result.Message = "Session validation failed";
                return result;
            }

            UserData? user = await _userManager.GetUserByEmail(userEmail);
            if (user == null)
            {
                result.Code = "DeleteApiKey:3";
                result.Message = "User not found";
                return result;
            }

            if (!user.Permissions.IsAdmin)
            {
                result.Code = "DeleteApiKey:4";
                result.Message = "User is not an admin";
                return result;
            }

            // Delete the API key
            return await _apiKeyManager.DeleteApiKey(user.Email, id);
        }
    }
}
