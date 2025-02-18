using IqraCore.Entities.Helpers;
using IqraCore.Entities.Modem;
using IqraCore.Models.Modem;
using IqraInfrastructure.Managers.ModemPorts;
using IqraInfrastructure.Repositories.Modem;

namespace IqraInfrastructure.Managers.Modem
{
    public class ModemManager
    {
        private readonly ModemRepository _modemRepository;
        private readonly ModemPortsManager _modemPortsManager;

        public ModemManager(ModemRepository modemRepository, ModemPortsManager modemPortsManager)
        {
            _modemRepository = modemRepository;
            _modemPortsManager = modemPortsManager;
        }

        public async Task<FunctionReturnResult<List<ModemModel>?>> GetModemListAsModel()
        {
            var result = new FunctionReturnResult<List<ModemModel>?>();

            var databaseModems = await _modemRepository.GetModems();
            if (databaseModems == null)
            {
                result.Code = "GetModemListAsModel:1";
                result.Message = "Modems not found in database";
                return result;
            }

            var currentDetectedModems = _modemPortsManager.GetAllModems();
            if (currentDetectedModems == null)
            {
                result.Code = "GetModemListAsModel:2";
                result.Message = "Modems not found in service";
                return result;
            }

            List<ModemModel> modemModelList = new List<ModemModel>();
            foreach (var dbModem in databaseModems)
            {
                ModemModel currentModemModel = new ModemModel()
                {
                    IMEI = dbModem.IMEI,
                    AssignedNumber = dbModem.AssignedNumber,
                    FriendlyName = dbModem.FriendlyName,
                    IsEnabled = dbModem.IsEnabled,
                    LastSeenConnected = dbModem.LastSeenConnected,
                    LastSeenReady = dbModem.LastSeenReady
                };

                var currentDetectedModem = currentDetectedModems.FirstOrDefault(x => x.IMEI == dbModem.IMEI);
                if (currentDetectedModem != null)
                {
                    currentModemModel.PortId = currentDetectedModem.ParentPort;
                    currentModemModel.State = currentDetectedModem.ModemManager.State;
                    currentModemModel.SimState = currentDetectedModem.ModemManager.SimState;

                    if (currentModemModel.State == ModemStateEnum.Ready)
                    {
                        if (currentModemModel.SimState != ModemSimStateEnum.Unknown || currentModemModel.State != ModemStateEnum.Error)
                        {
                            currentModemModel.OperatorName = currentDetectedModem.ModemManager.NetworkOperator;
                            currentModemModel.SignalStrength = currentDetectedModem.ModemManager.SignalStrength;
                        }

                        if (currentModemModel.SimState == ModemSimStateEnum.Ready)
                        {
                            currentModemModel.IsInCall = currentDetectedModem.ModemManager.IsInCall;
                        }
                    }
                }

                modemModelList.Add(currentModemModel);
            }

            result.Success = true;
            result.Data = modemModelList;
            return result;
        }
    }
}
