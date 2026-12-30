using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using MTCore.Entities.Helpers;
using MTInfrastructure.Managers.User;

namespace ModemTelApp.Middlewares
{
    public class DashboardSessionFilter : IAsyncActionFilter
    {
        public const string UserItemKey = "DashboardUser";

        private readonly UserManager _userManager;

        public DashboardSessionFilter(UserManager userManager)
        {
            _userManager = userManager;
        }

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var cookies = context.HttpContext.Request.Cookies;
            var session = await _userManager.ValidateDashboardSession(cookies["userEmail"], cookies["sessionId"], cookies["authKey"]);
            if (!session.Success)
            {
                context.Result = new ObjectResult(new FunctionReturnResult { Code = session.Code, Message = session.Message })
                {
                    StatusCode = session.Code == "Session:4" ? StatusCodes.Status403Forbidden : StatusCodes.Status401Unauthorized
                };
                return;
            }

            bool isBodyMissing = context.ActionDescriptor.Parameters.Any(p =>
                p.BindingInfo?.BindingSource == BindingSource.Body &&
                (!context.ActionArguments.TryGetValue(p.Name, out var value) || value == null));
            if (isBodyMissing)
            {
                context.Result = new ObjectResult(new FunctionReturnResult { Code = "Request:INVALID_BODY", Message = "The request is not valid" });
                return;
            }

            context.HttpContext.Items[UserItemKey] = session.Data;
            await next();
        }
    }
}
