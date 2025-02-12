using IqraCore.Entities.User;
using IqraCore.Models.AppAuthentication;
using IqraInfrastructure.Managers.User;
using Microsoft.AspNetCore.Mvc;
using System.Reflection;

namespace IqraPhysicalNumberApp.Controllers
{
    public class AppAuthenticationController : Controller
    {
        private readonly UserManager _userManager;

        public AppAuthenticationController(UserManager userManager)
        {
            _userManager = userManager;
        }

        [HttpPost("/auth/register")]
        public async Task<IActionResult> Register([FromBody] RegisterModel model)
        {
            if (!TryValidateModel(model))
            {
                return BadRequest(new { success = false, message = "Invalid email or password" });
            }

            UserData? user = await _userManager.GetUserByEmail(model.Email);
            if (user != null)
            {
                return BadRequest(new { success = false, message = "User already exists" });
            }

            user = await _userManager.RegisterUser(model);

            UserSession? session = await _userManager.CreateUserSession(user.Email);
            if (session == null)
            {
                return BadRequest(new { success = false, message = "Error while creating session" });
            }

            return Ok(new { success = true, sessionId = session.Id, authKey = session.Token });
        }

        [HttpPost("/auth/login")]
        public async Task<IActionResult> Login([FromBody] LoginModel model)
        {
            if (!TryValidateModel(model))
            {
                return BadRequest(new { success = false, message = "Invalid email or password" });
            }

            UserData? user = await _userManager.GetUserByEmail(model.Email);
            if (user == null || !_userManager.ValidatePassword(user, model.Password))
            {
                return BadRequest(new { success = false, message = "Invalid email or password" });
            }

            UserSession? session = await _userManager.CreateUserSession(user.Email);
            if (session == null)
            {
                return BadRequest(new { success = false, message = "Error while creating session" });
            }

            return Ok(new { success = true, sessionId = session.Id, authKey = session.Token });
        }
    }
}
