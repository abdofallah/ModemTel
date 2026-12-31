using Microsoft.AspNetCore.Mvc;
using ModemTelApp.Middlewares;
using MTCore.Entities.Api;
using MTInfrastructure.Managers.Api;

namespace ModemTelApp.Controllers.Api.v1
{
    [ServiceFilter(typeof(ApiNumberAccessFilter))]
    public abstract class ApiV1ControllerBase : ControllerBase
    {
        protected ApiKeyData ApiKey => (ApiKeyData)HttpContext.Items["ApiKeyData"]!;
        protected IReadOnlyCollection<string>? AllowedNumberIds => ApiNumberGuard.GetAllowedNumbers(ApiKey);
    }
}
