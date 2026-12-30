using Microsoft.AspNetCore.Mvc;
using ModemTelApp.Middlewares;
using MTCore.Entities.User;

namespace ModemTelApp.Controllers.App.User
{
    [ServiceFilter(typeof(DashboardSessionFilter))]
    public abstract class DashboardControllerBase : Controller
    {
        protected UserData CurrentUser => (UserData)HttpContext.Items[DashboardSessionFilter.UserItemKey]!;
    }
}
