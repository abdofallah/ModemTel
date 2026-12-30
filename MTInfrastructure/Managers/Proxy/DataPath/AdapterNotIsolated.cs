using MTCore.Entities.Helpers;
using MTCore.Entities.Proxy;
using MTCore.Interfaces.Proxy;

namespace MTInfrastructure.Managers.Proxy.DataPath
{
    public class AdapterNotIsolated : IAdapterIsolation
    {
        public FunctionReturnResult Check()
        {
            return new FunctionReturnResult
            {
                Code = ProxyCodes.NotIsolated,
                Message = "The proxy is not available yet. ModemTel cannot guarantee that Windows will not use the SIM's data for this PC's own internet traffic, for example when Wi-Fi drops"
            };
        }
    }
}
