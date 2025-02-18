using IqraCore.Entities.Helpers;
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
    }
}
