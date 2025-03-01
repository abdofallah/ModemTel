using IqraCore.Entities.Helpers;
using IqraCore.Entities.User;
using IqraCore.Models.Phone.PhoneNumber;
using IqraInfrastructure.Managers.Phone;
using IqraInfrastructure.Managers.User;
using Microsoft.AspNetCore.Mvc;

namespace IqraPhysicalNumberApp.Controllers.App.User
{
    public class AppPhoneNumbersController : Controller
    {
        private readonly UserManager _userManager;
        private readonly PhoneNumberManager _phoneNumberManager;

        public AppPhoneNumbersController(UserManager userManager, PhoneNumberManager phoneNumberManager)
        {
            _userManager = userManager;
            _phoneNumberManager = phoneNumberManager;
        }

        [HttpGet("/app/phone-numbers")]
        public async Task<FunctionReturnResult<List<PhoneNumberResponseModel>>> GetPhoneNumbers()
        {
            var result = new FunctionReturnResult<List<PhoneNumberResponseModel>>();

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                result.Code = "GetPhoneNumbers:1";
                result.Message = "Invalid session data";
                return result;
            }

            if (!(await _userManager.ValidateSession(userEmail, sessionId, authKey)))
            {
                result.Code = "GetPhoneNumbers:2";
                result.Message = "Session validation failed";
                return result;
            }

            UserData? user = await _userManager.GetUserByEmail(userEmail);
            if (user == null)
            {
                result.Code = "GetPhoneNumbers:3";
                result.Message = "User not found";
                return result;
            }

            if (!user.Permissions.IsAdmin)
            {
                result.Code = "GetPhoneNumbers:4";
                result.Message = "User is not admin";
                return result;
            }

            // todo returning all as in admin mode
            return await _phoneNumberManager.GetPhoneNumbers(null);
        }

        [HttpGet("/app/phone-numbers/{id}")]
        public async Task<FunctionReturnResult<PhoneNumberResponseModel>> GetPhoneNumberById(string id)
        {
            var result = new FunctionReturnResult<PhoneNumberResponseModel>();

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                result.Code = "GetPhoneNumberById:1";
                result.Message = "Invalid session data";
                return result;
            }

            if (!(await _userManager.ValidateSession(userEmail, sessionId, authKey)))
            {
                result.Code = "GetPhoneNumberById:2";
                result.Message = "Session validation failed";
                return result;
            }

            UserData? user = await _userManager.GetUserByEmail(userEmail);
            if (user == null)
            {
                result.Code = "GetPhoneNumberById:3";
                result.Message = "User not found";
                return result;
            }

            if (!user.Permissions.IsAdmin)
            {
                result.Code = "GetPhoneNumberById:4";
                result.Message = "User is not admin";
                return result;
            }

            return await _phoneNumberManager.GetPhoneNumberById(id);
        }

        [HttpPost("/app/phone-numbers")]
        public async Task<FunctionReturnResult<PhoneNumberResponseModel>> CreatePhoneNumber([FromBody] PhoneNumberCreateModel model)
        {
            var result = new FunctionReturnResult<PhoneNumberResponseModel>();

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                result.Code = "CreatePhoneNumber:1";
                result.Message = "Invalid session data";
                return result;
            }

            if (!(await _userManager.ValidateSession(userEmail, sessionId, authKey)))
            {
                result.Code = "CreatePhoneNumber:2";
                result.Message = "Session validation failed";
                return result;
            }

            UserData? user = await _userManager.GetUserByEmail(userEmail);
            if (user == null)
            {
                result.Code = "CreatePhoneNumber:3";
                result.Message = "User not found";
                return result;
            }

            if (!user.Permissions.IsAdmin)
            {
                result.Code = "CreatePhoneNumber:4";
                result.Message = "User is not admin";
                return result;
            }

            // Create the phone number
            return await _phoneNumberManager.CreatePhoneNumber(user.Email, model);
        }

        [HttpPut("/app/phone-numbers/{id}")]
        public async Task<FunctionReturnResult<PhoneNumberResponseModel>> UpdatePhoneNumber(string id, [FromBody] PhoneNumberUpdateModel model)
        {
            var result = new FunctionReturnResult<PhoneNumberResponseModel>();

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                result.Code = "UpdatePhoneNumber:1";
                result.Message = "Invalid session data";
                return result;
            }

            if (!(await _userManager.ValidateSession(userEmail, sessionId, authKey)))
            {
                result.Code = "UpdatePhoneNumber:2";
                result.Message = "Session validation failed";
                return result;
            }

            UserData? user = await _userManager.GetUserByEmail(userEmail);
            if (user == null)
            {
                result.Code = "UpdatePhoneNumber:3";
                result.Message = "User not found";
                return result;
            }

            if (!user.Permissions.IsAdmin)
            {
                result.Code = "UpdatePhoneNumber:4";
                result.Message = "User is not admin";
                return result;
            }

            // Update the phone number
            return await _phoneNumberManager.UpdatePhoneNumber(id, model);
        }
    }
}
