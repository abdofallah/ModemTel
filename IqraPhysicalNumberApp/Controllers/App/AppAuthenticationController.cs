using IqraCore.Entities.Helpers;
using IqraCore.Entities.User;
using IqraCore.Models.App.Authentication;
using IqraInfrastructure.Managers.User;
using Microsoft.AspNetCore.Mvc;

namespace IqraPhysicalNumberApp.Controllers.App
{
    public class AppAuthenticationController : Controller
    {
        private readonly UserManager _userManager;

        public AppAuthenticationController(UserManager userManager)
        {
            _userManager = userManager;
        }

        [HttpPost("/auth/login")]
        public async Task<FunctionReturnResult<UserSession?>> Login([FromBody] LoginModel model)
        {
            var result = new FunctionReturnResult<UserSession?>();

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (!string.IsNullOrEmpty(sessionId) && !string.IsNullOrEmpty(authKey) && !string.IsNullOrEmpty(userEmail))
            {
                if (await _userManager.ValidateSession(userEmail, sessionId, authKey))
                {
                    result.Success = true;
                    result.Data = new UserSession
                    {
                        Id = sessionId,
                        Token = authKey
                    };
                    return result;
                }
            }

            if (!TryValidateModel(model))
            {
                result.Code = "AppAuthenticationController:Login:1";
                result.Message = "Invalid login data provided.";
                return result;
            }

            if (string.IsNullOrWhiteSpace(model.Email))
            {
                result.Code = "AppAuthenticationController:Login:2";
                result.Message = "Email cannot be empty.";
                return result;
            }

            if (string.IsNullOrWhiteSpace(model.Password))
            {
                result.Code = "AppAuthenticationController:Login:3";
                result.Message = "Password cannot be empty.";
                return result;
            }

            UserData? user = await _userManager.GetUserByEmail(model.Email);
            if (user == null || !_userManager.ValidatePassword(user, model.Password))
            {
                result.Code = "AppAuthenticationController:Login:4";
                result.Message = "Invalid email or password.";
                return result;
            }

            UserSession? session = await _userManager.CreateUserSession(user.Email);
            if (session == null)
            {
                result.Code = "AppAuthenticationController:Login:5";
                result.Message = "Failed to create user session.";
                return result;
            }

            result.Success = true;
            result.Data = new UserSession
            {
                Id = session.Id,
                Token = session.Token
            };
            return result;
        }
    }
}
