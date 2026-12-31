using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Live;
using MTInfrastructure.Managers.User;
using Microsoft.AspNetCore.Mvc;

namespace ModemTelApp.Controllers.App
{
    public class AppCallListenController : Controller
    {
        private readonly UserManager _userManager;
        private readonly CallListenManager _callListenManager;
        private readonly IHostApplicationLifetime _applicationLifetime;

        public AppCallListenController(UserManager userManager, CallListenManager callListenManager, IHostApplicationLifetime applicationLifetime)
        {
            _userManager = userManager;
            _callListenManager = callListenManager;
            _applicationLifetime = applicationLifetime;
        }

        [HttpGet("/app/calls/{id}/listen")]
        public async Task Listen(string id)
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
            await _callListenManager.RunConnectionAsync(socket, id, userEmail ?? string.Empty, async () =>
            {
                var session = await _userManager.ValidateDashboardSession(userEmail, sessionId, authKey);
                if (session.Success) return 0;
                return session.Code == "Session:4" ? DashboardSocket.CloseNotAdmin : DashboardSocket.CloseSessionInvalid;
            }, cts.Token);
        }
    }
}
