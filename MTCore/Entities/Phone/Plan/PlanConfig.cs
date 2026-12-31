using MongoDB.Bson.Serialization.Attributes;
using System.Text.Json.Serialization;

namespace MTCore.Entities.Phone.Plan
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PlanCycleTypeEnum { Days, Monthly, None }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PlanBundleKindEnum { Minutes, Data, Sms }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PlanUnitEnum { Minutes, MB, GB, Messages }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PlanDestinationsEnum { Local, Any, Countries }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PlanServiceEnum { Calls, Sms, Data }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PayAsYouGoModeEnum { Off, Fallback, Main }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PlanSyncTypeEnum { Ussd, Sms }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PlanRuleTargetEnum { BundleLeft, BundleUsed, Credit, Expiry, NothingActive }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PlanRuleMissingEnum { Error, Zero }

    [BsonIgnoreExtraElements]
    public class PlanConfig
    {
        public string Name { get; set; } = string.Empty;
        public decimal Price { get; set; } = 0;
        public string Currency { get; set; } = string.Empty;
        public bool IsEnabled { get; set; } = true;
        public string? TimeZone { get; set; } = null;
        public PlanCycle Cycle { get; set; } = new PlanCycle();
        public int DataUnitBase { get; set; } = 1024;
        public List<PlanBundle> Bundles { get; set; } = new List<PlanBundle>();
        public PlanPayAsYouGo PayAsYouGo { get; set; } = new PlanPayAsYouGo();
        public List<PlanRate> Rates { get; set; } = new List<PlanRate>();
        public List<int> WarningLevels { get; set; } = new List<int> { 80, 95 };
        public int ExpiryWarningDays { get; set; } = 3;
        public PlanDataMargin DataMargin { get; set; } = new PlanDataMargin();
        public List<PlanSyncMethod> SyncMethods { get; set; } = new List<PlanSyncMethod>();
        public PlanSchedule Schedule { get; set; } = new PlanSchedule();
        public string? WebhookUrl { get; set; } = null;
        public List<string> NotifyEmails { get; set; } = new List<string>();
    }

    [BsonIgnoreExtraElements]
    public class PlanCycle
    {
        public PlanCycleTypeEnum Type { get; set; } = PlanCycleTypeEnum.None;
        public int Days { get; set; } = 28;
        public string? StartDate { get; set; } = null;
        public string? StartTime { get; set; } = null;
        public int MonthDay { get; set; } = 1;
        public bool RenewsAutomatically { get; set; } = true;
    }

    [BsonIgnoreExtraElements]
    public class PlanBundle
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public PlanBundleKindEnum Kind { get; set; }
        public decimal? Amount { get; set; } = null;
        public PlanUnitEnum Unit { get; set; }
        public bool IsUnlimited { get; set; } = false;
        public PlanDestinationsEnum Destinations { get; set; } = PlanDestinationsEnum.Local;
        public List<string> Countries { get; set; } = new List<string>();
        public bool CountIncoming { get; set; } = false;
        public int RoundingSeconds { get; set; } = 60;
        public bool RollsOver { get; set; } = false;
        public bool IsLimitedToApps { get; set; } = false;
        public DateTime? ExpiresAt { get; set; } = null;
    }

    [BsonIgnoreExtraElements]
    public class PlanPayAsYouGo
    {
        public PayAsYouGoModeEnum Mode { get; set; } = PayAsYouGoModeEnum.Off;
        public bool? Calls { get; set; } = null;
        public bool? Sms { get; set; } = null;
        public bool? Data { get; set; } = null;
    }

    [BsonIgnoreExtraElements]
    public class PlanRate
    {
        public PlanServiceEnum Service { get; set; }
        public PlanDestinationsEnum Destinations { get; set; } = PlanDestinationsEnum.Any;
        public List<string> Countries { get; set; } = new List<string>();
        public decimal Price { get; set; }
        public int RoundingSeconds { get; set; } = 60;
    }

    [BsonIgnoreExtraElements]
    public class PlanDataMargin
    {
        public decimal Percent { get; set; } = 5;
        public decimal Megabytes { get; set; } = 100;
    }

    [BsonIgnoreExtraElements]
    public class PlanSchedule
    {
        public int EveryHours { get; set; } = 0;
        public int AfterUses { get; set; } = 0;
    }

    [BsonIgnoreExtraElements]
    public class PlanSyncMethod
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public PlanSyncTypeEnum Type { get; set; }
        public PlanUssdRequest? Ussd { get; set; } = null;
        public PlanSmsRequest? Sms { get; set; } = null;
        public List<PlanSyncRule> Rules { get; set; } = new List<PlanSyncRule>();
    }

    [BsonIgnoreExtraElements]
    public class PlanUssdRequest
    {
        public string Code { get; set; } = string.Empty;
        public List<PlanUssdStep> Steps { get; set; } = new List<PlanUssdStep>();
        public PlanUssdNextPage? NextPage { get; set; } = null;
    }

    [BsonIgnoreExtraElements]
    public class PlanUssdStep
    {
        public string Answer { get; set; } = string.Empty;
        public string Expect { get; set; } = string.Empty;
        public string? PageText { get; set; } = null;
    }

    [BsonIgnoreExtraElements]
    public class PlanUssdNextPage
    {
        public string Answer { get; set; } = string.Empty;
        public string Expect { get; set; } = string.Empty;
        public int MaxPages { get; set; } = 3;
    }

    [BsonIgnoreExtraElements]
    public class PlanSmsRequest
    {
        public string Number { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public string Sender { get; set; } = string.Empty;
        public int WaitSeconds { get; set; } = 60;
    }

    [BsonIgnoreExtraElements]
    public class PlanSyncRule
    {
        public string Id { get; set; } = string.Empty;
        public PlanRuleTargetEnum Target { get; set; }
        public string? BundleId { get; set; } = null;
        public string Pattern { get; set; } = string.Empty;
        public PlanUnitEnum? Unit { get; set; } = null;
        public string? DateFormat { get; set; } = null;
        public bool IsRequired { get; set; } = true;
        public PlanRuleMissingEnum WhenMissing { get; set; } = PlanRuleMissingEnum.Error;
    }
}
