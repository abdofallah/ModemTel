using MTCore.Entities.Helpers;
using MTCore.Models.Phone.Call;
using MTCore.Models.Phone.Message;
using MTInfrastructure.Managers.Phone;
using Microsoft.AspNetCore.Mvc;

namespace ModemTelApp.Controllers.App.User
{
    public class AppUserHistoryController : DashboardControllerBase
    {
        private readonly HistoryManager _historyManager;

        public AppUserHistoryController(HistoryManager historyManager)
        {
            _historyManager = historyManager;
        }

        [HttpGet("/app/calls")]
        public async Task<FunctionReturnResult<CallHistoryResultModel>> GetCalls([FromQuery] CallHistoryRequestModel request)
        {
            return await _historyManager.GetCallHistory(request);
        }

        [HttpGet("/app/calls/{id}")]
        public async Task<FunctionReturnResult<CallDetailsModel>> GetCall(string id)
        {
            return await _historyManager.GetCallDetails(id);
        }

        [HttpGet("/app/messages")]
        public async Task<FunctionReturnResult<MessageHistoryResultModel>> GetMessages([FromQuery] MessageHistoryRequestModel request)
        {
            return await _historyManager.GetMessageHistory(request);
        }

        [HttpGet("/app/messages/{id}")]
        public async Task<FunctionReturnResult<MessageHistoryItemModel>> GetMessage(string id)
        {
            return await _historyManager.GetMessageDetails(id);
        }
    }
}
