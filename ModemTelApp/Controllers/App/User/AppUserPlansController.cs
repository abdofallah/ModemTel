using MTCore.Entities.Helpers;
using MTCore.Entities.Phone.Plan;
using MTCore.Models.Phone.Plan;
using MTInfrastructure.Managers.Phone;
using MTInfrastructure.Plans;
using Microsoft.AspNetCore.Mvc;

namespace ModemTelApp.Controllers.App.User
{
    public class AppUserPlansController : DashboardControllerBase
    {
        private readonly PlanManager _planManager;
        private readonly BalanceCheckManager _balanceCheckManager;

        public AppUserPlansController(PlanManager planManager, BalanceCheckManager balanceCheckManager)
        {
            _planManager = planManager;
            _balanceCheckManager = balanceCheckManager;
        }

        [HttpGet("/app/plans")]
        public async Task<FunctionReturnResult<List<PlanItemModel>>> GetPlans()
        {
            return await _planManager.GetPlans();
        }

        [HttpGet("/app/phone-numbers/{id}/plan")]
        public async Task<FunctionReturnResult<PlanItemModel>> GetPlan(string id)
        {
            return await _planManager.GetPlan(id);
        }

        [HttpPut("/app/phone-numbers/{id}/plan")]
        public async Task<FunctionReturnResult<PlanItemModel>> SavePlan(string id, [FromBody] PlanConfig plan)
        {
            return await _planManager.SavePlan(id, plan);
        }

        [HttpDelete("/app/phone-numbers/{id}/plan")]
        public async Task<FunctionReturnResult> DeletePlan(string id)
        {
            return await _planManager.DeletePlan(id);
        }

        [HttpPost("/app/phone-numbers/{id}/plan/correction")]
        public async Task<FunctionReturnResult<PlanItemModel>> CorrectPlan(string id, [FromBody] PlanCorrectionModel model)
        {
            return await _planManager.CorrectPlan(id, model);
        }

        [HttpPost("/app/phone-numbers/{id}/plan/confirm-renewal")]
        public async Task<FunctionReturnResult<PlanItemModel>> ConfirmRenewal(string id)
        {
            return await _planManager.ConfirmRenewal(id);
        }

        [HttpGet("/app/plan-templates")]
        public FunctionReturnResult<List<PlanTemplateModel>> GetTemplates()
        {
            return new FunctionReturnResult<List<PlanTemplateModel>> { Success = true, Data = PlanTemplates.GetTemplates(DateTime.Now) };
        }

        [HttpPost("/app/phone-numbers/{id}/plan/sync")]
        public async Task<FunctionReturnResult<PlanRunModel>> StartSync(string id)
        {
            return await _balanceCheckManager.StartSync(id);
        }

        [HttpPost("/app/phone-numbers/{id}/plan/test")]
        public async Task<FunctionReturnResult<PlanRunModel>> StartTest(string id, [FromBody] PlanTestRequestModel request)
        {
            return await _balanceCheckManager.StartTest(id, request);
        }

        [HttpGet("/app/plan-runs/{runId}")]
        public FunctionReturnResult<PlanRunModel> GetRun(string runId)
        {
            return _balanceCheckManager.GetRun(runId);
        }

        [HttpPost("/app/plan-runs/{runId}/cancel")]
        public FunctionReturnResult CancelRun(string runId)
        {
            return _balanceCheckManager.CancelRun(runId);
        }

        [HttpPost("/app/plan-runs/{runId}/apply")]
        public async Task<FunctionReturnResult<PlanItemModel>> ApplyRun(string runId)
        {
            return await _balanceCheckManager.ApplyRun(runId);
        }

        [HttpPost("/app/plan-rules/suggest")]
        public FunctionReturnResult<PlanRuleSuggestionModel> SuggestRule([FromBody] PlanRuleSuggestRequestModel request)
        {
            return PlanRules.Suggest(request);
        }

        [HttpGet("/app/phone-numbers/{id}/plan/history")]
        public async Task<FunctionReturnResult<PlanHistoryModel>> GetHistory(string id, [FromQuery] PlanHistoryRequestModel request)
        {
            return await _planManager.GetHistory(id, request);
        }
    }
}
