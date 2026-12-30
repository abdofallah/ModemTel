using MTCore.Entities.Helpers;
using MTCore.Models.App;
using MTInfrastructure.Managers.App;
using Microsoft.AspNetCore.Mvc;

namespace ModemTelApp.Controllers.App.User
{
    public class AppUserDashboardController : DashboardControllerBase
    {
        private readonly OverviewManager _overviewManager;
        private readonly NotificationManager _notificationManager;
        private readonly UpdateManager _updateManager;

        public AppUserDashboardController(OverviewManager overviewManager, NotificationManager notificationManager, UpdateManager updateManager)
        {
            _overviewManager = overviewManager;
            _notificationManager = notificationManager;
            _updateManager = updateManager;
        }

        [HttpGet("/app/me")]
        public FunctionReturnResult<CurrentUserModel> GetCurrentUser()
        {
            return new FunctionReturnResult<CurrentUserModel>
            {
                Success = true,
                Data = new CurrentUserModel
                {
                    Email = CurrentUser.Email,
                    FirstName = CurrentUser.FirstName,
                    LastName = CurrentUser.LastName,
                    IsAdmin = CurrentUser.Permissions.IsAdmin,
                    AppVersion = _updateManager.CurrentVersion
                }
            };
        }

        [HttpGet("/app/overview")]
        public async Task<FunctionReturnResult<OverviewModel>> GetOverview([FromQuery] string? from, [FromQuery] string? to)
        {
            return await _overviewManager.GetOverview(from, to);
        }

        [HttpGet("/app/notifications")]
        public async Task<FunctionReturnResult<NotificationListModel>> GetNotifications([FromQuery] bool unreadOnly = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 25)
        {
            return await _notificationManager.GetNotifications(unreadOnly, page, pageSize);
        }

        [HttpPost("/app/notifications/{id}/read")]
        public async Task<FunctionReturnResult> MarkNotificationRead(string id)
        {
            return await _notificationManager.MarkRead(id);
        }

        [HttpPost("/app/notifications/read-all")]
        public async Task<FunctionReturnResult> MarkAllNotificationsRead()
        {
            return await _notificationManager.MarkAllRead();
        }

        [HttpGet("/app/updates")]
        public FunctionReturnResult<UpdateStatusModel> GetUpdateStatus()
        {
            return _updateManager.GetStatus();
        }

        [HttpPost("/app/updates/check")]
        public async Task<FunctionReturnResult<UpdateStatusModel>> CheckForUpdates()
        {
            return await _updateManager.CheckForUpdates();
        }
    }
}
