using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.App;
using MTInfrastructure.Managers.Live;
using MTInfrastructure.Managers.User;
using Microsoft.AspNetCore.Mvc;

namespace ModemTelApp.Controllers.App
{
    public class AppLiveController : Controller
    {
        private readonly UserManager _userManager;
        private readonly LiveEventsManager _liveEventsManager;
        private readonly UpdateManager _updateManager;
        private readonly IHostApplicationLifetime _applicationLifetime;

        public AppLiveController(UserManager userManager, LiveEventsManager liveEventsManager, UpdateManager updateManager, IHostApplicationLifetime applicationLifetime)
        {
            _userManager = userManager;
            _liveEventsManager = liveEventsManager;
            _updateManager = updateManager;
            _applicationLifetime = applicationLifetime;
        }

        [HttpGet("/app/live")]
        public async Task Live()
        {
            if (!HttpContext.WebSockets.IsWebSocketRequest)
            {
                Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            if (!RequestOrigin.IsSameHost(Request.Headers.Origin, Request.Host.Value))
            {
                Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            string? userEmail = Request.Cookies["userEmail"];
            string? sessionId = Request.Cookies["sessionId"];
            string? authKey = Request.Cookies["authKey"];

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted, _applicationLifetime.ApplicationStopping);
            using var socket = await HttpContext.WebSockets.AcceptWebSocketAsync();
            await _liveEventsManager.RunConnectionAsync(socket, _updateManager.CurrentVersion, async () =>
            {
                var session = await _userManager.ValidateDashboardSession(userEmail, sessionId, authKey);
                if (session.Success) return 0;
                return session.Code == "Session:4" ? LiveEventsManager.CloseNotAdmin : LiveEventsManager.CloseSessionInvalid;
            }, cts.Token);
        }
    }
}
