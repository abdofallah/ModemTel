using MTCore.Entities.Phone.Plan;
using MTCore.Models.Common;

namespace MTCore.Models.Phone.Plan
{
    public class PlanItemModel
    {
        public string PhoneNumberId { get; set; } = string.Empty;
        public string PhoneNumberName { get; set; } = string.Empty;
        public string? ModemIMEI { get; set; }
        public PlanConfig? Plan { get; set; }
        public PlanStateModel? State { get; set; }
    }

    public class PlanStateModel
    {
        public string Status { get; set; } = "NotLimited";
        public string Message { get; set; } = string.Empty;
        public DateTime CycleStart { get; set; }
        public DateTime? CycleEnd { get; set; }
        public int? DaysLeft { get; set; }
        public bool IsExpired { get; set; }
        public bool IsRenewalUnconfirmed { get; set; }
        public PlanServiceStateModel Calls { get; set; } = new PlanServiceStateModel();
        public PlanServiceStateModel Sms { get; set; } = new PlanServiceStateModel();
        public PlanServiceStateModel Data { get; set; } = new PlanServiceStateModel();
        public List<PlanBundleStateModel> Bundles { get; set; } = new List<PlanBundleStateModel>();
        public decimal? Credit { get; set; }
        public string Currency { get; set; } = string.Empty;
        public decimal Spent { get; set; }
        public PlanSyncStateModel Sync { get; set; } = new PlanSyncStateModel();
    }

    public class PlanServiceStateModel
    {
        public string Status { get; set; } = "NotLimited";
        public string? Code { get; set; }
        public string Message { get; set; } = string.Empty;
        public bool IsPayAsYouGo { get; set; }
        public string? LocalUsedUp { get; set; }
    }

    public class PlanBundleStateModel
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Unit { get; set; } = string.Empty;
        public bool IsUnlimited { get; set; }
        public bool IsLimitedToApps { get; set; }
        public long? Amount { get; set; }
        public long RolledOver { get; set; }
        public long? Remaining { get; set; }
        public long? Used { get; set; }
        public double? UsedPercent { get; set; }
        public DateTime? ExpiresAt { get; set; }
        public bool IsExpired { get; set; }
        public long? CountedAtSync { get; set; }
        public long? OperatorAtSync { get; set; }
        public DateTime? SyncedAt { get; set; }
    }

    public class PlanSyncStateModel
    {
        public bool IsRunning { get; set; }
        public DateTime? LastSuccessAt { get; set; }
        public DateTime? LastAttemptAt { get; set; }
        public string? Code { get; set; }
        public string? Message { get; set; }
        public int Failures { get; set; }
        public bool IsPartial { get; set; }
    }

    public class PlanCorrectionModel
    {
        public List<PlanBundleCorrectionModel>? Bundles { get; set; }
        public decimal? Credit { get; set; }
        public string? Note { get; set; }
    }

    public class PlanBundleCorrectionModel
    {
        public string BundleId { get; set; } = string.Empty;
        public decimal Remaining { get; set; }
        public PlanUnitEnum Unit { get; set; }
    }

    public class PlanHistoryRequestModel
    {
        public string[]? Type { get; set; }
        public string? From { get; set; }
        public string? To { get; set; }
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 25;
    }

    public class PlanHistoryItemModel
    {
        public string Id { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public DateTime At { get; set; }
        public string? Note { get; set; }
        public string? ReferenceId { get; set; }
        public string? Destination { get; set; }
        public long Amount { get; set; }
        public string? Unit { get; set; }
        public List<PlanLedgerCharge> Charges { get; set; } = new List<PlanLedgerCharge>();
        public List<PlanLedgerBalance> Balances { get; set; } = new List<PlanLedgerBalance>();
        public decimal Cost { get; set; }
        public decimal? CreditBefore { get; set; }
        public decimal? CreditAfter { get; set; }
    }

    public class PlanHistoryModel : PagedResultModel<PlanHistoryItemModel>
    {
    }

    public class PlanRefusalModel
    {
        public string PhoneNumberId { get; set; } = string.Empty;
        public long? Remaining { get; set; }
        public string Unit { get; set; } = string.Empty;
        public decimal? Credit { get; set; }
        public DateTime? RenewsAt { get; set; }
    }

    public class PlanTemplateModel
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public bool IsExample { get; set; }
        public string? Source { get; set; }
        public string? CheckedOn { get; set; }
        public PlanConfig Plan { get; set; } = new PlanConfig();
    }

    public class PlanTestRequestModel
    {
        public PlanSyncMethod? Method { get; set; }
        public List<PlanBundle>? Bundles { get; set; }
    }

    public class PlanRunModel
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string PhoneNumberId { get; set; } = string.Empty;
        public bool IsTest { get; set; }
        public string Status { get; set; } = "Running";
        public string? Step { get; set; }
        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
        public DateTime? FinishedAt { get; set; }
        public string? Code { get; set; }
        public string? Message { get; set; }
        public List<PlanRunMethodModel> Methods { get; set; } = new List<PlanRunMethodModel>();
    }

    public class PlanRunMethodModel
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Status { get; set; } = "Running";
        public string? Code { get; set; }
        public string? Message { get; set; }
        public List<PlanRunPageModel> Pages { get; set; } = new List<PlanRunPageModel>();
        public string? Text { get; set; }
        public List<PlanRuleResultModel> Rules { get; set; } = new List<PlanRuleResultModel>();
    }

    public class PlanRunPageModel
    {
        public string Text { get; set; } = string.Empty;
        public string? Answer { get; set; }
        public List<PlanMenuOptionModel> Options { get; set; } = new List<PlanMenuOptionModel>();
    }

    public class PlanMenuOptionModel
    {
        public string Answer { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
    }

    public class PlanRuleResultModel
    {
        public string RuleId { get; set; } = string.Empty;
        public bool IsFound { get; set; }
        public bool IsZeroConcluded { get; set; }
        public string? Value { get; set; }
        public int? Start { get; set; }
        public int? Length { get; set; }
        public string? Message { get; set; }
    }

    public class PlanRuleSuggestRequestModel
    {
        public string? Text { get; set; }
        public int Start { get; set; }
        public int Length { get; set; }
        public PlanRuleTargetEnum Target { get; set; }
        public PlanBundleKindEnum? Kind { get; set; }
    }

    public class PlanRuleSuggestionModel
    {
        public string Pattern { get; set; } = string.Empty;
        public string Preview { get; set; } = string.Empty;
        public PlanUnitEnum? Unit { get; set; }
        public string? DateFormat { get; set; }
    }

    public class BalanceCheckSaveModel
    {
        public bool SwitchTo2G { get; set; }
    }
}
