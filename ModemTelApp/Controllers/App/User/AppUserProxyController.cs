using Microsoft.AspNetCore.Mvc;
using MTCore.Entities.Helpers;
using MTCore.Models.Proxy;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Proxy;

namespace ModemTelApp.Controllers.App.User
{
    public class AppUserProxyController : DashboardControllerBase
    {
        private readonly ProxyManager _proxyManager;

        public AppUserProxyController(ProxyManager proxyManager)
        {
            _proxyManager = proxyManager;
        }

        [HttpGet("/app/proxies")]
        public async Task<FunctionReturnResult<List<ProxyModel>>> GetProxies([FromQuery] string? from)
        {
            if (!HistoryFilters.TryParseDates(from, null, out var fromUtc, out _))
            {
                return new FunctionReturnResult<List<ProxyModel>> { Code = "GetProxies:INVALID_DATES", Message = "The date is not valid" };
            }
            return await _proxyManager.GetProxies(fromUtc);
        }

        [HttpGet("/app/modems/{imei}/proxy")]
        public async Task<FunctionReturnResult<ProxyModel>> GetProxy(string imei, [FromQuery] string? from)
        {
            if (!HistoryFilters.TryParseDates(from, null, out var fromUtc, out _))
            {
                return new FunctionReturnResult<ProxyModel> { Code = "GetProxy:INVALID_DATES", Message = "The date is not valid" };
            }
            return await _proxyManager.GetProxy(imei, fromUtc);
        }

        [HttpPut("/app/modems/{imei}/proxy")]
        public async Task<FunctionReturnResult<ProxyModel>> SaveProxy(string imei, [FromBody] ProxySaveModel model, [FromQuery] string? from)
        {
            if (!HistoryFilters.TryParseDates(from, null, out var fromUtc, out _))
            {
                return new FunctionReturnResult<ProxyModel> { Code = "SaveProxy:INVALID_DATES", Message = "The date is not valid" };
            }
            return await _proxyManager.SaveProxy(imei, model, fromUtc);
        }
    }
}
