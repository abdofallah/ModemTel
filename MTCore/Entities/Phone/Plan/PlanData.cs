using MongoDB.Bson.Serialization.Attributes;
using System.Text.Json.Serialization;

namespace MTCore.Entities.Phone.Plan
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PlanEntryTypeEnum { Call, Sms, Data, SyncCorrection, ManualCorrection, CycleStart, PlanChange }

    public enum PlanSourceEnum { Bundle, PayAsYouGo, NotCounted, NotCovered }

    [BsonIgnoreExtraElements]
    public class PlanData
    {
        [BsonId]
        public string PhoneNumberId { get; set; } = string.Empty;
        public string HomeCountry { get; set; } = string.Empty;
        public string ConfigVersion { get; set; } = Guid.NewGuid().ToString("N");
        public PlanConfig Config { get; set; } = new PlanConfig();
        public PlanStateData State { get; set; } = new PlanStateData();
        public List<PlanLedgerEntry> PendingEntries { get; set; } = new List<PlanLedgerEntry>();
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    [BsonIgnoreExtraElements]
    public class PlanStateData
    {
        public DateTime CycleStart { get; set; }
        public DateTime? CycleEnd { get; set; } = null;
        public bool IsRenewalUnconfirmed { get; set; } = false;
        public List<PlanBalance> Balances { get; set; } = new List<PlanBalance>();
        public decimal? Credit { get; set; } = null;
        public decimal SpentInCycle { get; set; } = 0;
        public decimal SpentTotal { get; set; } = 0;
        public List<PlanUse> ActiveUses { get; set; } = new List<PlanUse>();
        public List<string> Notified { get; set; } = new List<string>();
        public PlanSyncState Sync { get; set; } = new PlanSyncState();
    }

    [BsonIgnoreExtraElements]
    public class PlanBalance
    {
        public string BundleId { get; set; } = string.Empty;
        public long? Amount { get; set; } = null;
        public long? Remaining { get; set; } = null;
        public long RolledOver { get; set; } = 0;
        public long RolledOverRemaining { get; set; } = 0;
        public long ChargedTotal { get; set; } = 0;
        public DateTime? ExpiresAt { get; set; } = null;
        public long? CountedAtSync { get; set; } = null;
        public long? OperatorAtSync { get; set; } = null;
        public DateTime? SyncedAt { get; set; } = null;
    }

    [BsonIgnoreExtraElements]
    public class PlanUse
    {
        public string Id { get; set; } = string.Empty;
        public PlanServiceEnum Service { get; set; }
        public bool IsIncoming { get; set; } = false;
        public string? Destination { get; set; } = null;
        public string? Country { get; set; } = null;
        public bool IsSpecialNumber { get; set; } = false;
        public bool IsEmergency { get; set; } = false;
        public DateTime StartedAt { get; set; }
        public DateTime? AnsweredAt { get; set; } = null;
        public List<PlanSegment> Segments { get; set; } = new List<PlanSegment>();
    }

    [BsonIgnoreExtraElements]
    public class PlanSegment
    {
        public PlanSourceEnum Source { get; set; }
        public string? BundleId { get; set; } = null;
        public long Block { get; set; } = 1;
        public long Count { get; set; } = 0;
        public decimal BlockCost { get; set; } = 0;
    }

    [BsonIgnoreExtraElements]
    public class PlanSyncState
    {
        public DateTime? LastSuccessAt { get; set; } = null;
        public DateTime? LastAttemptAt { get; set; } = null;
        public string? Code { get; set; } = null;
        public string? Message { get; set; } = null;
        public int Failures { get; set; } = 0;
        public bool IsPartial { get; set; } = false;
        public int UsesSinceSync { get; set; } = 0;
    }

    [BsonIgnoreExtraElements]
    public class PlanLedgerEntry
    {
        [BsonId]
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string PhoneNumberId { get; set; } = string.Empty;
        public PlanEntryTypeEnum Type { get; set; }
        public DateTime At { get; set; }
        public string? Note { get; set; } = null;
        public string? ReferenceId { get; set; } = null;
        public string? Destination { get; set; } = null;
        public long Amount { get; set; } = 0;
        public string? Unit { get; set; } = null;
        public List<PlanLedgerCharge> Charges { get; set; } = new List<PlanLedgerCharge>();
        public List<PlanLedgerBalance> Balances { get; set; } = new List<PlanLedgerBalance>();
        public decimal Cost { get; set; } = 0;
        public decimal? CreditBefore { get; set; } = null;
        public decimal? CreditAfter { get; set; } = null;
    }

    [BsonIgnoreExtraElements]
    public class PlanLedgerCharge
    {
        public string BundleId { get; set; } = string.Empty;
        public string BundleName { get; set; } = string.Empty;
        public long Amount { get; set; }
    }

    [BsonIgnoreExtraElements]
    public class PlanLedgerBalance
    {
        public string BundleId { get; set; } = string.Empty;
        public string BundleName { get; set; } = string.Empty;
        public long? Before { get; set; }
        public long? After { get; set; }
    }
}
