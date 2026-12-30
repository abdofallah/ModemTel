using MTCore.Entities.Helpers;
using MTCore.Entities.Proxy;
using MTCore.Interfaces.Proxy;
using System.Net;

namespace MTInfrastructure.Managers.Proxy.DataPath
{
    public class UnsupportedDataPath : IModemDataPath
    {
        private const string Message = "The proxy is only being built for Windows. It is not available on this system";

        public Task<FunctionReturnResult> CheckAvailable(CancellationToken cancellationToken)
        {
            return Task.FromResult(new FunctionReturnResult { Code = ProxyCodes.NotSupported, Message = Message });
        }

        public Task<FunctionReturnResult<ModemNameLookup>> LookupName(string host, CancellationToken cancellationToken)
        {
            return Task.FromResult(new FunctionReturnResult<ModemNameLookup> { Code = ProxyCodes.NotSupported, Message = Message });
        }

        public Task<FunctionReturnResult<IModemDataConnection>> OpenConnection(IPAddress address, int port, CancellationToken cancellationToken)
        {
            return Task.FromResult(new FunctionReturnResult<IModemDataConnection> { Code = ProxyCodes.NotSupported, Message = Message });
        }

        public bool OwnsAddress(IPAddress address)
        {
            return false;
        }
    }
}
