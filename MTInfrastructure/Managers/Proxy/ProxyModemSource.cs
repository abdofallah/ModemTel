using Microsoft.Extensions.Logging;
using MTCore.Entities.Enums;
using MTCore.Entities.Helpers;
using MTCore.Entities.Proxy;
using MTCore.Interfaces.Proxy;
using MTInfrastructure.Managers.Modem.Quectel;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Managers.Phone;
using MTInfrastructure.Managers.Proxy.DataPath;
using MTInfrastructure.Repositories.Modem;

namespace MTInfrastructure.Managers.Proxy
{
    public class ProxyModemSource : IProxyModemSource
    {
        private readonly ModemRepository _modemRepository;
        private readonly ModemPortsManager _modemPortsManager;
        private readonly IAdapterIsolation? _isolation = null;
        private readonly BalanceCheckGate? _balanceCheckGate = null;
        private readonly IAdbClient? _adb = null;
        private readonly AdbLink? _adbLink = null;
        private readonly ILogger? _logger = null;
        private readonly byte[]? _program = null;

        public ProxyModemSource(ModemRepository modemRepository, ModemPortsManager modemPortsManager, IAdapterIsolation isolation)
        {
            _modemRepository = modemRepository;
            _modemPortsManager = modemPortsManager;
            _isolation = isolation;
        }

        public ProxyModemSource(ModemRepository modemRepository, ModemPortsManager modemPortsManager, BalanceCheckGate balanceCheckGate, IAdbClient adb, AdbLink adbLink, ILogger logger)
        {
            _modemRepository = modemRepository;
            _modemPortsManager = modemPortsManager;
            _balanceCheckGate = balanceCheckGate;
            _adb = adb;
            _adbLink = adbLink;
            _logger = logger;
            _program = ModemHelperDataPath.ReadProgram();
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
            if (_adb != null) return new ModemHelperDataPath(() => CheckModem(imei), () => CanStart(imei), _adb, _adbLink!, _program, _logger!);
            return OperatingSystem.IsWindows() ? new WindowsAdapterDataPath(() => FindAdapter(imei), _isolation!) : new UnsupportedDataPath();
        }

        private FunctionReturnResult CheckModem(string imei)
        {
            var modem = _modemPortsManager.GetModemByIMEI(imei).modemInfo;
            if (modem == null) return new FunctionReturnResult { Code = ProxyCodes.ModemDisconnected, Message = "The modem is not connected" };
            if (modem.ModemType != ModemTypeEnum.QuectelEG25)
            {
                return new FunctionReturnResult { Code = ProxyCodes.NotSupported, Message = "The proxy is not available for this modem. It works only with the EG25-G on community firmware" };
            }
            if (_modemPortsManager.GetAllModems().Values.Count(m => m.modemInfo?.ModemType == ModemTypeEnum.QuectelEG25) > 1)
            {
                return new FunctionReturnResult { Code = ProxyCodes.NotSupported, Message = "The proxy works with one EG25 at a time. More than one is connected" };
            }
            return new FunctionReturnResult { Success = true };
        }

        private async Task<FunctionReturnResult> CanStart(string imei)
        {
            if (_balanceCheckGate!.IsCheckRunning(imei) || await _modemRepository.GetRestoreMode(imei) != null)
            {
                return new FunctionReturnResult { Code = ProxyCodes.NoConnection, Message = "The proxy waits until the balance check is over and the modem is back on its normal network" };
            }
            return new FunctionReturnResult { Success = true };
        }

        private FunctionReturnResult<string> FindAdapter(string imei)
        {
            if (!OperatingSystem.IsWindows()) return new FunctionReturnResult<string> { Code = ProxyCodes.NotSupported };
            return WindowsModemAdapterFinder.Find(_modemPortsManager.GetModemByIMEI(imei).modemInfo?.ParentIdentifier);
        }
    }
}
