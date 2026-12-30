using MTCore.Entities.Phone.Plan;

namespace MTInfrastructure.Plans
{
    public static class PlanCodes
    {
        public const string MinutesExhausted = "PLAN_MINUTES_EXHAUSTED";
        public const string DataExhausted = "PLAN_DATA_EXHAUSTED";
        public const string SmsExhausted = "PLAN_SMS_EXHAUSTED";
        public const string Expired = "PLAN_EXPIRED";
        public const string CreditExhausted = "CREDIT_EXHAUSTED";
        public const string NotCovered = "DESTINATION_NOT_COVERED";
        public const string ModemBusy = "MODEM_BUSY";

        public static bool IsRefusal(string? code)
        {
            return code is MinutesExhausted or DataExhausted or SmsExhausted or Expired or CreditExhausted or NotCovered;
        }
    }

    public class PlanSnapshot
    {
        public string ConfigVersion { get; set; } = string.Empty;
        public DateTime CycleStart { get; set; }
        public decimal SpentTotal { get; set; }
        public Dictionary<string, long> Charged { get; set; } = new Dictionary<string, long>();
    }

    public class PlanValues
    {
        public Dictionary<string, long> Remaining { get; set; } = new Dictionary<string, long>();
        public Dictionary<string, DateTime> BundleExpiry { get; set; } = new Dictionary<string, DateTime>();
        public DateTime? PlanExpiry { get; set; } = null;
        public decimal? Credit { get; set; } = null;
    }

    public static class PlanEngine
    {
        public static PlanData Create(string phoneNumberId, string homeCountry, PlanConfig config, DateTime now)
        {
            var plan = new PlanData { PhoneNumberId = phoneNumberId, HomeCountry = homeCountry, Config = config };
            (plan.State.CycleStart, plan.State.CycleEnd) = PlanCalendar.GetCurrent(config, now);
            foreach (var bundle in config.Bundles) plan.State.Balances.Add(NewBalance(config, bundle));

            AddEntry(plan, PlanEntryTypeEnum.PlanChange, now, entry =>
            {
                entry.Note = "Plan created";
                foreach (var balance in plan.State.Balances) AddBalance(plan, entry, balance, null);
            });
            return plan;
        }

        public static void ChangeConfig(PlanData plan, PlanConfig config, DateTime now)
        {
            var oldConfig = plan.Config;
            var before = plan.State.Balances.ToDictionary(b => b.BundleId, GetRemaining);
            var balances = new List<PlanBalance>();

            foreach (var bundle in config.Bundles)
            {
                var old = oldConfig.Bundles.FirstOrDefault(b => b.Id == bundle.Id);
                var balance = plan.State.Balances.FirstOrDefault(b => b.BundleId == bundle.Id);
                if (old == null || balance == null || old.Kind != bundle.Kind || old.IsUnlimited != bundle.IsUnlimited)
                {
                    balances.Add(NewBalance(config, bundle));
                    continue;
                }

                long? amount = GetAmount(config, bundle);
                if (amount != GetAmount(oldConfig, old))
                {
                    if (amount == null) balance.RolledOver = balance.RolledOverRemaining = 0;
                    balance.Remaining = amount == null ? null : Math.Clamp((balance.Remaining ?? amount.Value) + amount.Value - (balance.Amount ?? amount.Value), 0, amount.Value);
                    balance.Amount = amount;
                }
                if (old.ExpiresAt != bundle.ExpiresAt) balance.ExpiresAt = bundle.ExpiresAt;
                balances.Add(balance);
            }

            foreach (var use in plan.State.ActiveUses)
            {
                foreach (var segment in use.Segments.Where(s => s.BundleId != null && balances.All(b => b.BundleId != s.BundleId)))
                {
                    segment.Source = PlanSourceEnum.NotCovered;
                    segment.BundleId = null;
                }
            }

            plan.Config = config;
            plan.ConfigVersion = Guid.NewGuid().ToString("N");
            plan.State.Balances = balances;
            if (!IsSameCycle(oldConfig, config))
            {
                (plan.State.CycleStart, plan.State.CycleEnd) = PlanCalendar.GetCurrent(config, now);
                plan.State.IsRenewalUnconfirmed = false;
            }

            AddEntry(plan, PlanEntryTypeEnum.PlanChange, now, entry =>
            {
                entry.Note = "Plan changed";
                foreach (var balance in balances)
                {
                    long? old = before.GetValueOrDefault(balance.BundleId);
                    if (old != GetRemaining(balance)) AddBalance(plan, entry, balance, old);
                }
            });
            PlanEvents.Rearm(plan, now);
        }

        public static bool Advance(PlanData plan, DateTime now)
        {
            bool advanced = false;
            while (plan.Config.Cycle.RenewsAutomatically && !plan.State.IsRenewalUnconfirmed && plan.State.CycleEnd <= now)
            {
                advanced = true;
                if (plan.State.Credit < plan.Config.Price)
                {
                    SetRenewalUnconfirmed(plan, now, "Renewal not confirmed: the credit is lower than the price");
                    break;
                }
                StartCycle(plan, plan.State.CycleEnd!.Value, true);
            }
            return advanced;
        }

        public static bool ConfirmRenewal(PlanData plan, DateTime now)
        {
            if (!plan.State.IsRenewalUnconfirmed) return false;
            StartCycle(plan, now, false);
            return true;
        }

        public static bool IsExpired(PlanData plan, DateTime now)
        {
            return plan.State.CycleEnd <= now && (!plan.Config.Cycle.RenewsAutomatically || plan.State.IsRenewalUnconfirmed);
        }

        public static string? Reserve(PlanData plan, PlanUse use, long needed, DateTime now, bool force = false)
        {
            bool isActive = plan.State.ActiveUses.Any(u => u.Id == use.Id);
            bool mustCount = force || !plan.Config.IsEnabled;
            string? code = Cover(plan, use, needed, now, mustCount);
            if (code != null && mustCount)
            {
                AddSegment(use, new PlanSegment { Source = PlanSourceEnum.NotCovered, Count = needed - GetCovered(use) });
                code = null;
            }
            if (code == null && !isActive) plan.State.ActiveUses.Add(use);
            return code;
        }

        public static string? Probe(PlanData plan, PlanUse use, DateTime now, long needed = 1)
        {
            var copy = new PlanUse
            {
                Id = Guid.NewGuid().ToString("N"),
                Service = use.Service,
                IsIncoming = use.IsIncoming,
                Country = use.Country,
                IsSpecialNumber = use.IsSpecialNumber,
                IsEmergency = use.IsEmergency,
                StartedAt = now
            };
            return Cover(plan, copy, needed, now);
        }

        public static void Release(PlanData plan, string useId)
        {
            plan.State.ActiveUses.RemoveAll(u => u.Id == useId);
        }

        public static bool Commit(PlanData plan, string useId, long actual, DateTime now)
        {
            var use = plan.State.ActiveUses.FirstOrDefault(u => u.Id == useId);
            if (use == null) return false;

            if (GetCovered(use) < actual) Reserve(plan, use, actual, now, true);
            plan.State.ActiveUses.Remove(use);

            long start = 0;
            foreach (var segment in use.Segments)
            {
                long count = Math.Clamp(DivideUp(actual - start, segment.Block), 0, segment.Count);
                start += segment.Block * segment.Count;
                segment.Count = count;
            }

            AddEntry(plan, ToEntryType(use.Service), now, entry =>
            {
                entry.Id = GetEntryId(plan.PhoneNumberId, use.Service, use.Id);
                entry.ReferenceId = use.Service == PlanServiceEnum.Data ? null : use.Id;
                entry.Destination = use.Destination;
                entry.Amount = actual;
                entry.Unit = GetUnit(use.Service);
                entry.CreditBefore = plan.State.Credit;

                foreach (var group in use.Segments.Where(s => s.Source == PlanSourceEnum.Bundle && s.Count > 0).GroupBy(s => s.BundleId!))
                {
                    var balance = GetBalance(plan, group.Key);
                    long amount = group.Sum(s => s.Block * s.Count);
                    balance.ChargedTotal += amount;
                    if (balance.Remaining != null) Take(balance, amount);
                    entry.Charges.Add(new PlanLedgerCharge { BundleId = group.Key, BundleName = GetName(plan, group.Key), Amount = amount });
                }

                entry.Cost = use.Segments.Sum(s => s.BlockCost * s.Count);
                plan.State.SpentInCycle += entry.Cost;
                plan.State.SpentTotal += entry.Cost;
                if (plan.State.Credit != null) plan.State.Credit = Math.Max(0, plan.State.Credit.Value - entry.Cost);
                entry.CreditAfter = plan.State.Credit;
            });

            if (use.Service != PlanServiceEnum.Data) plan.State.Sync.UsesSinceSync++;
            return true;
        }

        public static string GetEntryId(string phoneNumberId, PlanServiceEnum service, string useId)
        {
            return $"{phoneNumberId}:{service}:{useId}";
        }

        public static PlanSnapshot TakeSnapshot(PlanData plan)
        {
            return new PlanSnapshot
            {
                ConfigVersion = plan.ConfigVersion,
                CycleStart = plan.State.CycleStart,
                SpentTotal = plan.State.SpentTotal,
                Charged = plan.State.Balances.ToDictionary(b => b.BundleId, b => b.ChargedTotal)
            };
        }

        public static bool IsSnapshotValid(PlanData plan, PlanSnapshot snapshot)
        {
            return plan.ConfigVersion == snapshot.ConfigVersion && plan.State.CycleStart == snapshot.CycleStart;
        }

        public static void Correct(PlanData plan, PlanValues values, PlanSnapshot? snapshot, PlanEntryTypeEnum type, string? note, DateTime now)
        {
            DateTime? reportedEnd = GetReportedEnd(plan, values, now);
            if (reportedEnd <= now && plan.Config.Cycle.RenewsAutomatically)
            {
                if (!plan.State.IsRenewalUnconfirmed) SetRenewalUnconfirmed(plan, now, "Renewal not confirmed: the operator says that the plan has ended");
            }
            else if (plan.State.IsRenewalUnconfirmed && type == PlanEntryTypeEnum.SyncCorrection)
            {
                bool isRefilled = values.Remaining.Any(r => r.Value > (GetRemaining(GetBalance(plan, r.Key)) ?? long.MaxValue));
                if (reportedEnd != null || isRefilled)
                {
                    StartCycle(plan, now, false, values.PlanExpiry != null ? null : values.Remaining.Keys.Concat(values.BundleExpiry.Keys).ToHashSet());
                }
            }
            if (reportedEnd != null) plan.State.CycleEnd = reportedEnd;

            AddEntry(plan, type, now, entry =>
            {
                entry.Note = note;
                foreach (var (bundleId, reported) in values.Remaining)
                {
                    var balance = GetBalance(plan, bundleId);
                    long? before = GetRemaining(balance);
                    long usedSince = snapshot == null ? 0 : Math.Max(0, balance.ChargedTotal - snapshot.Charged.GetValueOrDefault(bundleId));
                    long remaining = Math.Max(0, reported - usedSince);

                    long own = balance.Amount == null ? remaining : Math.Min(remaining, balance.Amount.Value);
                    balance.Remaining = own;
                    balance.RolledOverRemaining = remaining - own;
                    balance.RolledOver = Math.Max(balance.RolledOver, balance.RolledOverRemaining);
                    if (type == PlanEntryTypeEnum.SyncCorrection)
                    {
                        balance.CountedAtSync = before == null ? null : before + usedSince;
                        balance.OperatorAtSync = reported;
                        balance.SyncedAt = now;
                    }
                    AddBalance(plan, entry, balance, before);
                }

                foreach (var (bundleId, expiresAt) in values.BundleExpiry) GetBalance(plan, bundleId).ExpiresAt = expiresAt;

                entry.CreditBefore = plan.State.Credit;
                if (values.Credit != null)
                {
                    decimal spentSince = snapshot == null ? 0 : plan.State.SpentTotal - snapshot.SpentTotal;
                    plan.State.Credit = Math.Max(0, values.Credit.Value - spentSince);
                }
                entry.CreditAfter = plan.State.Credit;
            });
            PlanEvents.Rearm(plan, now);
        }

        public static PlanData GetUsed(PlanData plan, DateTime now)
        {
            var used = new PlanData
            {
                PhoneNumberId = plan.PhoneNumberId,
                HomeCountry = plan.HomeCountry,
                ConfigVersion = plan.ConfigVersion,
                Config = plan.Config,
                State = new PlanStateData
                {
                    CycleStart = plan.State.CycleStart,
                    CycleEnd = plan.State.CycleEnd,
                    IsRenewalUnconfirmed = plan.State.IsRenewalUnconfirmed,
                    Credit = plan.State.Credit,
                    SpentInCycle = plan.State.SpentInCycle,
                    SpentTotal = plan.State.SpentTotal,
                    Sync = plan.State.Sync,
                    Balances = plan.State.Balances.Select(b => new PlanBalance
                    {
                        BundleId = b.BundleId,
                        Amount = b.Amount,
                        Remaining = b.Remaining,
                        RolledOver = b.RolledOver,
                        RolledOverRemaining = b.RolledOverRemaining,
                        ChargedTotal = b.ChargedTotal,
                        ExpiresAt = b.ExpiresAt,
                        CountedAtSync = b.CountedAtSync,
                        OperatorAtSync = b.OperatorAtSync,
                        SyncedAt = b.SyncedAt
                    }).ToList()
                }
            };

            foreach (var use in plan.State.ActiveUses.Where(u => u.Service == PlanServiceEnum.Calls && u.AnsweredAt != null))
            {
                long left = (long)Math.Max(0, (now - use.AnsweredAt!.Value).TotalSeconds);
                foreach (var segment in use.Segments)
                {
                    long count = Math.Min(left / segment.Block, segment.Count);
                    left = Math.Max(0, left - segment.Block * segment.Count);
                    if (count == 0) break;

                    if (segment.Source == PlanSourceEnum.Bundle)
                    {
                        var balance = GetBalance(used, segment.BundleId!);
                        balance.ChargedTotal += segment.Block * count;
                        if (balance.Remaining != null) Take(balance, segment.Block * count);
                    }

                    decimal cost = segment.BlockCost * count;
                    used.State.SpentInCycle += cost;
                    used.State.SpentTotal += cost;
                    if (used.State.Credit != null) used.State.Credit = Math.Max(0, used.State.Credit.Value - cost);
                }
            }
            return used;
        }

        public static long GetCovered(PlanUse use)
        {
            return use.Segments.Sum(s => s.Block * s.Count);
        }

        public static long? GetRemaining(PlanBalance balance)
        {
            return balance.Remaining == null ? null : balance.Remaining + balance.RolledOverRemaining;
        }

        public static long GetAvailable(PlanData plan, PlanBalance balance, PlanUse? extra = null)
        {
            long? remaining = GetRemaining(balance);
            if (remaining == null) return long.MaxValue;
            return Math.Max(0, remaining.Value - GetUses(plan, extra).SelectMany(u => u.Segments).Where(s => s.BundleId == balance.BundleId).Sum(s => s.Block * s.Count));
        }

        public static bool IsBundleExpired(PlanData plan, PlanBalance balance, DateTime now)
        {
            return IsExpired(plan, now) || balance.ExpiresAt <= now;
        }

        public static bool IsPayAsYouGoAllowed(PlanConfig config, PlanServiceEnum service)
        {
            bool? choice = service switch
            {
                PlanServiceEnum.Calls => config.PayAsYouGo.Calls,
                PlanServiceEnum.Sms => config.PayAsYouGo.Sms,
                _ => config.PayAsYouGo.Data
            };
            return choice ?? config.PayAsYouGo.Mode != PayAsYouGoModeEnum.Off;
        }

        public static long GetDataMargin(PlanData plan)
        {
            long total = GetUsableBundles(plan.Config, PlanServiceEnum.Data)
                .Select(b => GetBalance(plan, b.Id)).Sum(b => (b.Amount ?? 0) + b.RolledOver);
            decimal megabytes = plan.Config.DataMargin.Megabytes * plan.Config.DataUnitBase * plan.Config.DataUnitBase;
            return (long)Math.Min(total * plan.Config.DataMargin.Percent / 100, megabytes);
        }

        public static List<PlanBundle> GetUsableBundles(PlanConfig config, PlanServiceEnum service)
        {
            var kind = GetKind(service);
            return config.Bundles.Where(b => b.Kind == kind && !b.IsLimitedToApps).ToList();
        }

        public static List<PlanBundle> GetCoveringBundles(PlanData plan, PlanUse use)
        {
            if (use.IsSpecialNumber) return new List<PlanBundle>();
            return GetUsableBundles(plan.Config, use.Service)
                .Where(b => (!use.IsIncoming || b.CountIncoming)
                    && (use.Service == PlanServiceEnum.Data || PlanDestination.Matches(b.Destinations, b.Countries, use, plan.HomeCountry)))
                .ToList();
        }

        public static PlanBundleKindEnum GetKind(PlanServiceEnum service)
        {
            return service switch
            {
                PlanServiceEnum.Calls => PlanBundleKindEnum.Minutes,
                PlanServiceEnum.Sms => PlanBundleKindEnum.Sms,
                _ => PlanBundleKindEnum.Data
            };
        }

        public static string GetUnit(PlanServiceEnum service)
        {
            return GetUnit(GetKind(service));
        }

        public static string GetUnit(PlanBundleKindEnum kind)
        {
            return kind switch { PlanBundleKindEnum.Minutes => "seconds", PlanBundleKindEnum.Sms => "messages", _ => "bytes" };
        }

        public static long? GetAmount(PlanConfig config, PlanBundle bundle)
        {
            return bundle.IsUnlimited || bundle.Amount == null ? null : ToBaseUnits(bundle.Amount.Value, bundle.Unit, config.DataUnitBase);
        }

        public static long ToBaseUnits(decimal amount, PlanUnitEnum unit, int dataUnitBase)
        {
            decimal megabyte = (decimal)dataUnitBase * dataUnitBase;
            return (long)Math.Floor(unit switch
            {
                PlanUnitEnum.Minutes => amount * 60,
                PlanUnitEnum.MB => amount * megabyte,
                PlanUnitEnum.GB => amount * megabyte * dataUnitBase,
                _ => amount
            });
        }

        public static PlanBalance GetBalance(PlanData plan, string bundleId)
        {
            return plan.State.Balances.First(b => b.BundleId == bundleId);
        }

        private static void StartCycle(PlanData plan, DateTime start, bool takesPrice, HashSet<string>? refilledBundles = null)
        {
            plan.State.CycleStart = start;
            plan.State.CycleEnd = PlanCalendar.GetEnd(plan.Config, start);
            plan.State.IsRenewalUnconfirmed = false;
            plan.State.SpentInCycle = 0;
            plan.State.Notified.Clear();

            AddEntry(plan, PlanEntryTypeEnum.CycleStart, start, entry =>
            {
                entry.CreditBefore = plan.State.Credit;
                if (takesPrice && plan.State.Credit != null) plan.State.Credit -= plan.Config.Price;
                entry.CreditAfter = plan.State.Credit;

                foreach (var bundle in plan.Config.Bundles.Where(b => b.ExpiresAt == null))
                {
                    var balance = GetBalance(plan, bundle.Id);
                    long? before = GetRemaining(balance);
                    bool isRefilled = refilledBundles == null || refilledBundles.Contains(bundle.Id);
                    long kept = isRefilled && bundle.RollsOver && balance.Amount != null ? balance.Remaining ?? 0 : 0;
                    balance.Amount = GetAmount(plan.Config, bundle);
                    balance.Remaining = isRefilled || balance.Amount == null ? balance.Amount : 0;
                    balance.RolledOver = balance.RolledOverRemaining = kept;
                    balance.ExpiresAt = null;
                    AddBalance(plan, entry, balance, before);
                }
            });
        }

        private static void SetRenewalUnconfirmed(PlanData plan, DateTime now, string note)
        {
            plan.State.IsRenewalUnconfirmed = true;
            AddEntry(plan, PlanEntryTypeEnum.PlanChange, now, entry => entry.Note = note);
        }

        private static DateTime? GetReportedEnd(PlanData plan, PlanValues values, DateTime now)
        {
            if (plan.Config.Cycle.Type == PlanCycleTypeEnum.None) return null;
            if (values.PlanExpiry != null) return values.PlanExpiry;

            return values.BundleExpiry
                .Where(e => e.Value > now && plan.Config.Bundles.Any(b => b.Id == e.Key && b.ExpiresAt == null))
                .Select(e => (DateTime?)e.Value)
                .Max();
        }

        private static string? Cover(PlanData plan, PlanUse use, long needed, DateTime now, bool mustCount = false)
        {
            var covering = GetCoveringBundles(plan, use);
            bool payAsYouGo = IsPayAsYouGoAllowed(plan.Config, use.Service);
            bool isFree = use.IsEmergency || (use.IsIncoming ? covering.Count == 0 : !payAsYouGo && plan.Config.Bundles.Count == 0);

            while (GetCovered(use) < needed)
            {
                long missing = needed - GetCovered(use);
                if (isFree)
                {
                    AddSegment(use, new PlanSegment { Source = PlanSourceEnum.NotCounted, Count = missing });
                    continue;
                }

                var usable = covering.Where(b => !IsBundleExpired(plan, GetBalance(plan, b.Id), now)).ToList();
                if (TakeFromBundle(plan, use, usable, missing, payAsYouGo || mustCount)) continue;

                if (!payAsYouGo)
                {
                    if (covering.Count == 0) return PlanCodes.NotCovered;
                    if (usable.Count == 0) return PlanCodes.Expired;
                    return use.Service switch
                    {
                        PlanServiceEnum.Calls => PlanCodes.MinutesExhausted,
                        PlanServiceEnum.Sms => PlanCodes.SmsExhausted,
                        _ => PlanCodes.DataExhausted
                    };
                }

                if (!TakeFromCredit(plan, use, missing)) return PlanCodes.CreditExhausted;
            }
            return null;
        }

        private static bool TakeFromBundle(PlanData plan, PlanUse use, List<PlanBundle> bundles, long missing, bool ignoresMargin)
        {
            if (use.Service == PlanServiceEnum.Data && !ignoresMargin)
            {
                var available = bundles.Select(b => GetAvailable(plan, GetBalance(plan, b.Id), use)).ToList();
                if (!available.Contains(long.MaxValue) && available.Sum() - missing < GetDataMargin(plan)) return false;
            }

            foreach (var bundle in bundles)
            {
                long block = use.Service == PlanServiceEnum.Calls ? Math.Max(1, bundle.RoundingSeconds) : 1;
                long count = Math.Min(DivideUp(missing, block), GetAvailable(plan, GetBalance(plan, bundle.Id), use) / block);
                if (count <= 0) continue;

                AddSegment(use, new PlanSegment { Source = PlanSourceEnum.Bundle, BundleId = bundle.Id, Block = block, Count = count });
                return true;
            }
            return false;
        }

        private static bool TakeFromCredit(PlanData plan, PlanUse use, long missing)
        {
            var rate = plan.Config.Rates.FirstOrDefault(r => r.Service == use.Service
                && (use.Service == PlanServiceEnum.Data || PlanDestination.Matches(r.Destinations, r.Countries, use, plan.HomeCountry)));

            long block = 1;
            decimal cost = 0;
            if (use.Service == PlanServiceEnum.Calls)
            {
                block = Math.Max(1, rate?.RoundingSeconds ?? 60);
                cost = (rate?.Price ?? 0) * block / 60;
            }
            else if (use.Service == PlanServiceEnum.Sms)
            {
                cost = rate?.Price ?? 0;
            }
            else
            {
                cost = (rate?.Price ?? 0) / ((decimal)plan.Config.DataUnitBase * plan.Config.DataUnitBase);
            }

            long count = DivideUp(missing, block);
            if (cost > 0 && plan.State.Credit != null)
            {
                decimal reserved = GetUses(plan, use).SelectMany(u => u.Segments).Sum(s => s.BlockCost * s.Count);
                decimal affordable = Math.Floor(Math.Max(0, plan.State.Credit.Value - reserved) / cost);
                if (affordable < count) count = (long)affordable;
            }
            if (count <= 0) return false;

            AddSegment(use, new PlanSegment { Source = PlanSourceEnum.PayAsYouGo, Block = block, Count = count, BlockCost = cost });
            return true;
        }

        private static IEnumerable<PlanUse> GetUses(PlanData plan, PlanUse? extra)
        {
            return extra == null || plan.State.ActiveUses.Contains(extra) ? plan.State.ActiveUses : plan.State.ActiveUses.Append(extra);
        }

        private static void AddSegment(PlanUse use, PlanSegment segment)
        {
            var last = use.Segments.LastOrDefault();
            if (last != null && last.Source == segment.Source && last.BundleId == segment.BundleId && last.Block == segment.Block && last.BlockCost == segment.BlockCost)
            {
                last.Count += segment.Count;
                return;
            }
            use.Segments.Add(segment);
        }

        private static void Take(PlanBalance balance, long amount)
        {
            long own = Math.Min(balance.Remaining!.Value, amount);
            balance.Remaining -= own;
            balance.RolledOverRemaining = Math.Max(0, balance.RolledOverRemaining - (amount - own));
        }

        private static long DivideUp(long value, long divisor)
        {
            return value <= 0 ? 0 : (value + divisor - 1) / divisor;
        }

        private static PlanBalance NewBalance(PlanConfig config, PlanBundle bundle)
        {
            long? amount = GetAmount(config, bundle);
            return new PlanBalance { BundleId = bundle.Id, Amount = amount, Remaining = amount, ExpiresAt = bundle.ExpiresAt };
        }

        private static bool IsSameCycle(PlanConfig a, PlanConfig b)
        {
            return a.TimeZone == b.TimeZone && a.Cycle.Type == b.Cycle.Type && a.Cycle.Days == b.Cycle.Days && a.Cycle.StartDate == b.Cycle.StartDate
                && a.Cycle.StartTime == b.Cycle.StartTime && a.Cycle.MonthDay == b.Cycle.MonthDay && a.Cycle.RenewsAutomatically == b.Cycle.RenewsAutomatically;
        }

        private static PlanEntryTypeEnum ToEntryType(PlanServiceEnum service)
        {
            return service switch { PlanServiceEnum.Calls => PlanEntryTypeEnum.Call, PlanServiceEnum.Sms => PlanEntryTypeEnum.Sms, _ => PlanEntryTypeEnum.Data };
        }

        private static string GetName(PlanData plan, string bundleId)
        {
            return plan.Config.Bundles.FirstOrDefault(b => b.Id == bundleId)?.Name ?? string.Empty;
        }

        private static void AddBalance(PlanData plan, PlanLedgerEntry entry, PlanBalance balance, long? before)
        {
            entry.Balances.Add(new PlanLedgerBalance { BundleId = balance.BundleId, BundleName = GetName(plan, balance.BundleId), Before = before, After = GetRemaining(balance) });
        }

        private static void AddEntry(PlanData plan, PlanEntryTypeEnum type, DateTime at, Action<PlanLedgerEntry> fill)
        {
            var entry = new PlanLedgerEntry { PhoneNumberId = plan.PhoneNumberId, Type = type, At = at };
            fill(entry);
            plan.PendingEntries.Add(entry);
        }
    }
}
