using MTInfrastructure.Managers.App;
using MTInfrastructure.Managers.User;
using Microsoft.AspNetCore.Mvc;

namespace ModemTelApp.Controllers
{
    public class ViewController : Controller
    {
        private readonly UserManager _userManager;
        private readonly AppManager _appManager;
        public ViewController(UserManager userManager, AppManager appManager)
        {
            _userManager = userManager;
            _appManager = appManager;
        }

        [HttpGet("/install")]
        public IActionResult Install()
        {
            var appInformationData = _appManager.GetAppInformationData();
            if (appInformationData.IsInitalized)
            {
                return RedirectToAction("App");
            }

            return View("App/Install");
        }

        [HttpGet("/")]
        public IActionResult Index()
        {
            var appInformationData = _appManager.GetAppInformationData();
            if (!appInformationData.IsInitalized)
            {
                return RedirectToAction("Install");
            }

            return RedirectToAction("App");
        }

        [HttpGet("/login")]
        public async Task<IActionResult> Login()
        {
            var appInformationData = _appManager.GetAppInformationData();
            if (!appInformationData.IsInitalized)
            {
                return RedirectToAction("Index");
            }

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                return View("App/Authentication");
            }

            if (!(await _userManager.ValidateSession(userEmail, sessionId, authKey)))
            {
                return View("App/Authentication");
            }

            return RedirectToAction("App");
        }

        [HttpGet("/logout")]
        public async Task<IActionResult> Logout()
        {
            var appInformationData = _appManager.GetAppInformationData();
            if (!appInformationData.IsInitalized)
            {
                return RedirectToAction("Index");
            }

            await _userManager.EndSession(Request.Cookies["userEmail"], Request.Cookies["sessionId"], Request.Cookies["authKey"]);

            Response.Cookies.Delete("sessionId");
            Response.Cookies.Delete("authKey");
            Response.Cookies.Delete("userEmail");

            return RedirectToAction("Index");
        }

        [HttpGet("/app")]
        public async Task<IActionResult> App()
        {
            var appInformationData = _appManager.GetAppInformationData();
            if (!appInformationData.IsInitalized)
            {
                return RedirectToAction("Index");
            }

            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];
            string? userEmail = Request.Cookies["userEmail"];

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(authKey) || string.IsNullOrEmpty(userEmail))
            {
                return RedirectToAction("Login");
            }

            if (!(await _userManager.ValidateSession(userEmail, sessionId, authKey)))
            {
                return RedirectToAction("Login");
            }

            return View("App/Index");
        }
    }
}
