using IqraCore.Entities.Helpers;
using IqraCore.Entities.Modem.Log;
using IqraCore.Entities.User;
using IqraCore.Models.Modem;
using IqraInfrastructure.Managers.Modem;
using IqraInfrastructure.Managers.User;
using Microsoft.AspNetCore.Mvc;

namespace IqraPhysicalNumberApp.Controllers
{
    public class AppModemController : Controller
    {

        private readonly UserManager _userManager;
        private readonly ModemManager _modemManager;

        public AppModemController(UserManager userManager, ModemManager modemManager)
        {
            _userManager = userManager;
            _modemManager = modemManager;
        }

        [HttpPost("/app/modems")]
        public async Task<FunctionReturnResult<List<ModemModel>?>> GetModems(int page = 0, int pageSize = 10)
        {
            var result = new FunctionReturnResult<List<ModemModel>?>();

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                result.Code = "GetModems:1";
                result.Message = "Invalid session data";
                return result;
            }

            if (!(await _userManager.ValidateSession(userEmail, sessionId, authKey)))
            {
                result.Code = "GetModems:2";
                result.Message = "Session validation failed";
                return result;
            }

            UserData? user = await _userManager.GetUserByEmail(userEmail);
            if (user == null)
            {
                result.Code = "GetModems:3";
                result.Message = "User not found";
                return result;
            }

            if (!user.Permissions.IsAdmin)
            {
                result.Code = "GetModems:4";
                result.Message = "User is not an admin";
                return result;
            }

            var modemModelListResult = await _modemManager.GetModemListAsModel();
            if (!modemModelListResult.Success)
            {
                result.Code = "GetModems:" + modemModelListResult.Code;
                result.Message = modemModelListResult.Message;
                return result;
            }

            result.Success = true;
            result.Data = modemModelListResult.Data;

            return result;
        }

        [HttpPost("/app/modems/{imei}/configuration/save")]
        public async Task<FunctionReturnResult> SaveModemConfiguration(string imei, [FromBody] ModemConfigurationSaveModel model)
        {
            var result = new FunctionReturnResult();

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                result.Code = "SaveModemConfiguration:1";
                result.Message = "Invalid session data";
                return result;
            }

            if (!(await _userManager.ValidateSession(userEmail, sessionId, authKey)))
            {
                result.Code = "SaveModemConfiguration:2";
                result.Message = "Session validation failed";
                return result;
            }

            UserData? user = await _userManager.GetUserByEmail(userEmail);
            if (user == null)
            {
                result.Code = "SaveModemConfiguration:3";
                result.Message = "User not found";
                return result;
            }

            if (!user.Permissions.IsAdmin)
            {
                result.Code = "SaveModemConfiguration:4";
                result.Message = "User is not an admin";
                return result;
            }

            var modemData = await _modemManager.GetModemDataFromDatabase(imei);
            if (!modemData.Success)
            {
                result.Code = "SaveModemConfiguration:" + modemData.Code;
                result.Message = modemData.Message;
                return result;
            }
            if (modemData.Data == null)
            {
                result.Code = "SaveModemConfiguration:5";
                result.Message = "Modem not found";
                return result;
            }

            var saveModemConfigurationResult = await _modemManager.SaveModemConfiguration(imei, model);
            if (!saveModemConfigurationResult.Success)
            {
                result.Code = "SaveModemConfiguration:" + saveModemConfigurationResult.Code;
                result.Message = saveModemConfigurationResult.Message;
                return result;
            }

            result.Success = true;
            return result;
        }

        [HttpPost("/app/modems/{imei}/logs")]
        public async Task<FunctionReturnResult<List<ModemLogModel>?>> GetModemLogs(string imei, [FromBody] ModemLogsRequestModel request)
        {
            var result = new FunctionReturnResult<List<ModemLogModel>?>();

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                result.Code = "GetModemLogs:1";
                result.Message = "Invalid session data";
                return result;
            }

            if (!(await _userManager.ValidateSession(userEmail, sessionId, authKey)))
            {
                result.Code = "GetModemLogs:2";
                result.Message = "Session validation failed";
                return result;
            }

            UserData? user = await _userManager.GetUserByEmail(userEmail);
            if (user == null)
            {
                result.Code = "GetModemLogs:3";
                result.Message = "User not found";
                return result;
            }

            if (!user.Permissions.IsAdmin)
            {
                result.Code = "GetModemLogs:4";
                result.Message = "User is not an admin";
                return result;
            }

            // Validate request
            if (request.MaxLogs <= 0 || request.MaxLogs > 1000)
            {
                result.Code = "GetModemLogs:5";
                result.Message = "Invalid max logs value. Must be between 1 and 1000";
                return result;
            }

            if (request.Until.HasValue && request.Since.HasValue && request.Until.Value <= request.Since.Value)
            {
                result.Code = "GetModemLogs:6";
                result.Message = "Invalid date range. 'Until' must be after 'Since'";
                return result;
            }

            var logsResult = await _modemManager.GetModemLogs(imei, request);
            if (!logsResult.Success)
            {
                result.Code = "GetModemLogs:" + logsResult.Code;
                result.Message = logsResult.Message;
                return result;
            }

            result.Success = true;
            result.Data = logsResult.Data;

            return result;
        }

        [HttpPost("/app/modems/{imei}/command/send")]
        public async Task<FunctionReturnResult<bool>> SendModemCommand(string imei, [FromBody] ModemCommandRequestModel request)
        {
            var result = new FunctionReturnResult<bool>();

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                result.Code = "SendModemCommand:1";
                result.Message = "Invalid session data";
                return result;
            }

            if (!(await _userManager.ValidateSession(userEmail, sessionId, authKey)))
            {
                result.Code = "SendModemCommand:2";
                result.Message = "Session validation failed";
                return result;
            }

            UserData? user = await _userManager.GetUserByEmail(userEmail);
            if (user == null)
            {
                result.Code = "SendModemCommand:3";
                result.Message = "User not found";
                return result;
            }

            if (!user.Permissions.IsAdmin)
            {
                result.Code = "SendModemCommand:4";
                result.Message = "User is not an admin";
                return result;
            }

            // Validate request
            if (string.IsNullOrWhiteSpace(request.Command))
            {
                result.Code = "SendModemCommand:5";
                result.Message = "Command cannot be empty";
                return result;
            }

            if (request.Type != "at" && request.Type != "ussd")
            {
                result.Code = "SendModemCommand:6";
                result.Message = "Invalid command type";
                return result;
            }

            var commandResult = await _modemManager.SendModemCommand(imei, request);
            if (!commandResult.Success)
            {
                result.Code = "SendModemCommand:" + commandResult.Code;
                result.Message = commandResult.Message;
                return result;
            }

            result.Success = true;
            result.Data = true;

            return result;
        }

        [HttpPost("/app/modems/{imei}/command/endcall")]
        public async Task<FunctionReturnResult<bool>> EndModemCall(string imei)
        {
            var result = new FunctionReturnResult<bool>();

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                result.Code = "EndModemCall:1";
                result.Message = "Invalid session data";
                return result;
            }

            if (!(await _userManager.ValidateSession(userEmail, sessionId, authKey)))
            {
                result.Code = "EndModemCall:2";
                result.Message = "Session validation failed";
                return result;
            }

            UserData? user = await _userManager.GetUserByEmail(userEmail);
            if (user == null)
            {
                result.Code = "EndModemCall:3";
                result.Message = "User not found";
                return result;
            }

            if (!user.Permissions.IsAdmin)
            {
                result.Code = "EndModemCall:4";
                result.Message = "User is not an admin";
                return result;
            }

            var endCallResult = await _modemManager.EndModemCall(imei);
            if (!endCallResult.Success)
            {
                result.Code = "EndModemCall:" + endCallResult.Code;
                result.Message = endCallResult.Message;
                return result;
            }

            result.Success = true;
            result.Data = true;
            return result;
        }

        [HttpPost("/app/modems/{imei}/command/cancelussd")]
        public async Task<FunctionReturnResult<bool>> CancelUssdSession(string imei)
        {
            var result = new FunctionReturnResult<bool>();

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                result.Code = "CancelUssdSession:1";
                result.Message = "Invalid session data";
                return result;
            }

            if (!(await _userManager.ValidateSession(userEmail, sessionId, authKey)))
            {
                result.Code = "CancelUssdSession:2";
                result.Message = "Session validation failed";
                return result;
            }

            UserData? user = await _userManager.GetUserByEmail(userEmail);
            if (user == null)
            {
                result.Code = "CancelUssdSession:3";
                result.Message = "User not found";
                return result;
            }

            if (!user.Permissions.IsAdmin)
            {
                result.Code = "CancelUssdSession:4";
                result.Message = "User is not an admin";
                return result;
            }

            var cancelUssdResult = await _modemManager.CancelUssdSession(imei);
            if (!cancelUssdResult.Success)
            {
                result.Code = "CancelUssdSession:" + cancelUssdResult.Code;
                result.Message = cancelUssdResult.Message;
                return result;
            }

            result.Success = true;
            result.Data = true;
            return result;
        }
    }
}
