using MTCore.Entities.Helpers;
using MTCore.Models.Modem;
using MTCore.Models.Phone.Plan;
using MTInfrastructure.Managers.Modem;
using Microsoft.AspNetCore.Mvc;

namespace ModemTelApp.Controllers.App.User
{
    public class AppModemController : DashboardControllerBase
    {
        private readonly ModemManager _modemManager;

        public AppModemController(ModemManager modemManager)
        {
            _modemManager = modemManager;
        }

        [HttpPost("/app/modems")]
        public async Task<FunctionReturnResult<List<ModemModel>?>> GetModems()
        {
            return await _modemManager.GetModemListAsModel();
        }

        [HttpGet("/app/modems/{imei}")]
        public async Task<FunctionReturnResult<ModemModel>> GetModem(string imei)
        {
            return await _modemManager.GetModem(imei);
        }

        [HttpPost("/app/modems/{imei}/configuration/save")]
        public async Task<FunctionReturnResult> SaveModemConfiguration(string imei, [FromBody] ModemConfigurationSaveModel model)
        {
            var result = new FunctionReturnResult();

            var modemData = await _modemManager.GetModemDataFromDatabase(imei);
            if (!modemData.Success)
            {
                result.Code = "SaveModemConfiguration:" + modemData.Code;
                result.Message = modemData.Message;
                return result;
            }
            if (modemData.Data == null)
            {
                result.Code = "SaveModemConfiguration:5";
                result.Message = "Modem not found";
                return result;
            }

            return await _modemManager.SaveModemConfiguration(modemData.Data, model);
        }

        [HttpPut("/app/modems/{imei}/balance-check")]
        public async Task<FunctionReturnResult> SaveBalanceCheck(string imei, [FromBody] BalanceCheckSaveModel model)
        {
            return await _modemManager.SaveBalanceCheck(imei, model.SwitchTo2G);
        }

        [HttpPost("/app/modems/{imei}/logs")]
        public async Task<FunctionReturnResult<ModemLogListModel?>> GetModemLogs(string imei, [FromBody] ModemLogsRequestModel request)
        {
            var result = new FunctionReturnResult<ModemLogListModel?>();

            // Validate request
            if (request.MaxLogs <= 0 || request.MaxLogs > 1000)
            {
                result.Code = "GetModemLogs:5";
                result.Message = "Invalid max logs value. Must be between 1 and 1000";
                return result;
            }

            if (request.Until.HasValue && request.Since.HasValue && request.Until.Value <= request.Since.Value)
            {
                result.Code = "GetModemLogs:6";
                result.Message = "Invalid date range. 'Until' must be after 'Since'";
                return result;
            }

            return await _modemManager.GetModemLogs(imei, request);
        }

        [HttpPost("/app/modems/{imei}/command/send")]
        public async Task<FunctionReturnResult<List<string>?>> SendModemCommand(string imei, [FromBody] ModemCommandRequestModel request)
        {
            var result = new FunctionReturnResult<List<string>?>();

            // Validate request
            if (string.IsNullOrWhiteSpace(request.Command))
            {
                result.Code = "SendModemCommand:5";
                result.Message = "Command cannot be empty";
                return result;
            }

            if (request.Type != "at" && request.Type != "ussd")
            {
                result.Code = "SendModemCommand:6";
                result.Message = "Invalid command type";
                return result;
            }

            return await _modemManager.SendModemCommand(imei, request);
        }

        [HttpPost("/app/modems/{imei}/command/rejectcall")]
        public async Task<FunctionReturnResult> RejectModemCall(string imei)
        {
            return await _modemManager.RejectModemCall(imei);
        }

        [HttpPost("/app/modems/{imei}/command/endcall")]
        public async Task<FunctionReturnResult> EndModemCall(string imei)
        {
            return await _modemManager.EndModemCall(imei);
        }

        [HttpPost("/app/modems/{imei}/command/cancelussd")]
        public async Task<FunctionReturnResult> CancelUssdSession(string imei)
        {
            return await _modemManager.CancelUssdSession(imei);
        }
    }
}
