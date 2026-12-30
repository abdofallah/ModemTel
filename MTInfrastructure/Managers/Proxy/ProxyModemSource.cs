using MTCore.Entities.Helpers;
using MTCore.Entities.Proxy;
using MTCore.Interfaces.Proxy;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Managers.Proxy.DataPath;
using MTInfrastructure.Repositories.Modem;

namespace MTInfrastructure.Managers.Proxy
{
    public class ProxyModemSource : IProxyModemSource
    {
        private readonly ModemRepository _modemRepository;
        private readonly ModemPortsManager _modemPortsManager;
        private readonly IAdapterIsolation _isolation;

        public ProxyModemSource(ModemRepository modemRepository, ModemPortsManager modemPortsManager, IAdapterIsolation isolation)
        {
            _modemRepository = modemRepository;
            _modemPortsManager = modemPortsManager;
            _isolation = isolation;
        }

        public async Task<List<ProxyModemInfo>> GetModems()
        {
            var modems = await _modemRepository.GetModems();
            return modems.Select(m => new ProxyModemInfo
            {
                IMEI = m.IMEI,
                Name = m.FriendlyName,
                PhoneNumberId = string.IsNullOrEmpty(m.AssignedPhoneNumberId) ? null : m.AssignedPhoneNumberId
            }).ToList();
        }

        public IModemDataPath CreateDataPath(string imei)
        {
            return OperatingSystem.IsWindows() ? new WindowsAdapterDataPath(() => FindAdapter(imei), _isolation) : new UnsupportedDataPath();
        }

        private FunctionReturnResult<string> FindAdapter(string imei)
        {
            if (!OperatingSystem.IsWindows()) return new FunctionReturnResult<string> { Code = ProxyCodes.NotSupported };
            return WindowsModemAdapterFinder.Find(_modemPortsManager.GetModemByIMEI(imei).modemInfo?.ParentIdentifier);
        }
    }
}
