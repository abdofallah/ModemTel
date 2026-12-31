using MTCore.Entities.Enums;
using MTCore.Entities.Modem;
using MTCore.Models.Modem;

namespace MTInfrastructure.Managers.Modem.Common
{
    public static class KeyPressStatus
    {
        private const string TestedModel = "SIM7600G-H";

        public static KeyPressesModel Get(ModemTypeEnum modemType, string? model)
        {
            bool isTested = modemType == ModemTypeEnum.Simcom7600 && model?.Contains(TestedModel, StringComparison.OrdinalIgnoreCase) == true;
            return isTested ? new KeyPressesModel { State = "Available" } : NotConfirmed();
        }

        public static KeyPressesModel Get((KeyPressStateEnum State, string? Code, string? Problem) helper, bool isLinkLost = false)
        {
            if (isLinkLost && helper.State is (KeyPressStateEnum.Available or KeyPressStateEnum.NotRunning))
            {
                return new KeyPressesModel { State = "Unknown", Code = "CANNOT_CHECK", Message = "Key presses cannot be checked at the moment, because the USB connection to the modem's helper is interrupted" };
            }
            if (helper.State == KeyPressStateEnum.NotUsed) return NotConfirmed();
            if (helper.State == KeyPressStateEnum.Available) return new KeyPressesModel { State = "Available" };

            bool isMissing = helper.State is KeyPressStateEnum.NotRunning or KeyPressStateEnum.AdbMissing || helper.Code == "SEVERAL_MODEMS";
            return new KeyPressesModel { State = isMissing ? "NotAvailable" : "Unknown", Code = helper.Code, Message = helper.Problem };
        }

        private static KeyPressesModel NotConfirmed()
        {
            return new KeyPressesModel { State = "Unknown", Code = "NOT_CONFIRMED", Message = "It is not confirmed that this modem reports received key presses" };
        }
    }
}
