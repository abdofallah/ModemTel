using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using MTCore.Entities.Api;
using MTInfrastructure.Managers.Api;
using System.Reflection;

namespace ModemTelApp.Middlewares
{
    public class ApiNumberAccessFilter : IAsyncActionFilter
    {
        private readonly ApiNumberGuard _apiNumberGuard;

        public ApiNumberAccessFilter(ApiNumberGuard apiNumberGuard)
        {
            _apiNumberGuard = apiNumberGuard;
        }

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            if (context.HttpContext.Items["ApiKeyData"] is not ApiKeyData apiKey)
            {
                context.Result = new UnauthorizedObjectResult(new { error = new { message = "Invalid API key", code = "unauthorized" } });
                return;
            }

            var scope = (context.ActionDescriptor as ControllerActionDescriptor)?.MethodInfo.GetCustomAttribute<ApiNumberScopeAttribute>();
            if (scope == null) throw new InvalidOperationException("This API route has no number check");

            await _apiNumberGuard.HideForbidden(apiKey, scope.Scope, context.ActionArguments);
            await next();
        }
    }
}
