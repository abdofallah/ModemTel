using MTCore.Entities.Phone.Plan;

namespace MTInfrastructure.Plans
{
    public class PlanEvent
    {
        public string Type { get; set; } = string.Empty;
        public string Severity { get; set; } = "warning";
        public string Title { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string? Code { get; set; } = null;
        public string? BundleId { get; set; } = null;
        public string? BundleName { get; set; } = null;
        public long? Remaining { get; set; } = null;
        public string? Unit { get; set; } = null;
        public bool IsLocalOnly { get; set; } = false;
    }

    public static class PlanEvents
    {
        public const string Low = "plan.low";
        public const string Exhausted = "plan.exhausted";
        public const string Expiring = "plan.expiring";
        public const string Renewed = "plan.renewed";
        public const string RenewalUnconfirmed = "plan.renewal_unconfirmed";
        public const string SyncFailed = "plan.sync_failed";
        public const string Difference = "plan.difference";
        public const int FailuresBeforeEvent = 3;
        private const int RearmPercent = 10;
        private const int RearmUnits = 10;

        public static List<PlanEvent> Collect(PlanData plan, DateTime now)
        {
            var events = new List<PlanEvent>();
            var current = new HashSet<string>();
            var actual = PlanEngine.GetUsed(plan, now);

            if (plan.State.IsRenewalUnconfirmed)
            {
                AddLimit(plan, events, current, "renewal", new PlanEvent
                {
                    Type = RenewalUnconfirmed,
                    Severity = "critical",
                    Title = "Renewal not confirmed",
                    Message = $"{plan.Config.Name} should have renewed, but this is not confirmed. Its bundles are not used until a balance check or you confirm it.",
                    Code = PlanCodes.Expired
                });
                return events;
            }

            foreach (var service in Enum.GetValues<PlanServiceEnum>())
            {
                var state = PlanView.BuildLimits(actual, service, now);
                bool hasBundles = PlanEngine.GetUsableBundles(plan.Config, service).Count > 0;
                bool isOut = state.Status == PlanStatus.Stopped || (state.IsPayAsYouGo && hasBundles);
                var local = isOut ? null : PlanView.BuildLocal(actual, service, now);
                if (!isOut && local == null) continue;

                string? code = (local ?? state).Code;
                bool isStopped = local == null ? state.Status == PlanStatus.Stopped : code != null;
                string kind = !isStopped ? "paid" : code == PlanCodes.CreditExhausted && hasBundles ? "credit" : "refused";
                string localName = service == PlanServiceEnum.Calls ? "Local calls" : "Local SMS";
                string outKey = local == null ? $"out:{service}:{kind}" : $"out:{service}:local:{kind}";
                var exhausted = new PlanEvent
                {
                    Type = Exhausted,
                    Severity = isStopped ? "critical" : "warning",
                    Title = isStopped && !plan.Config.IsEnabled ? "Used up, but not stopped"
                        : local != null ? $"{localName} {(isStopped ? "are refused" : "use the credit")}"
                        : isStopped ? "Plan used up" : "Now on pay as you go",
                    Message = $"{plan.Config.Name}: {PlanView.BuildService(actual, service, now).Message}",
                    Code = code,
                    Remaining = 0,
                    Unit = PlanEngine.GetUnit(service),
                    IsLocalOnly = local != null
                };
                if (isStopped) AddLimit(plan, events, current, outKey, exhausted);
                else Add(plan, events, current, outKey, exhausted);
                if (local != null) continue;

                var localKeys = new List<string> { $"out:{service}:local:{kind}{(isStopped && !plan.Config.IsEnabled ? ":off" : string.Empty)}" };
                if (kind == "credit") localKeys.Add($"out:{service}:local:paid");
                plan.State.Notified.AddRange(localKeys.Where(k => !plan.State.Notified.Contains(k)));
            }

            foreach (var bundle in plan.Config.Bundles)
            {
                var balance = PlanEngine.GetBalance(actual, bundle.Id);
                double? used = PlanView.GetUsedPercent(balance);
                int level = plan.Config.WarningLevels.Where(l => used >= l).DefaultIfEmpty(0).Max();
                if (level == 0) continue;

                long remaining = PlanEngine.GetRemaining(balance) ?? 0;
                foreach (int lower in plan.Config.WarningLevels.Where(l => l < level))
                {
                    current.Add($"low:{bundle.Id}:{lower}");
                    if (!plan.State.Notified.Contains($"low:{bundle.Id}:{lower}")) plan.State.Notified.Add($"low:{bundle.Id}:{lower}");
                }

                bool isOut = remaining < PlanView.GetBlock(bundle);
                var low = new PlanEvent
                {
                    Type = Low,
                    Title = isOut ? "Bundle used up" : "Plan running low",
                    Message = $"{plan.Config.Name}: {bundle.Name} has {PlanView.Format(plan, bundle.Kind, remaining)} left.",
                    BundleId = bundle.Id,
                    BundleName = bundle.Name,
                    Remaining = remaining,
                    Unit = PlanEngine.GetUnit(bundle.Kind)
                };
                bool isLocalBundle = PlanDestination.Matches(bundle.Destinations, bundle.Countries, new PlanUse { Country = plan.HomeCountry }, plan.HomeCountry);
                bool isServiceOut = events.Any(e => e.Type == Exhausted && e.Unit == low.Unit && (!e.IsLocalOnly || isLocalBundle));
                Add(plan, isServiceOut ? new List<PlanEvent>() : events, current, $"low:{bundle.Id}:{level}", low);
            }

            bool cannotRenew = !plan.Config.Cycle.RenewsAutomatically || plan.State.Credit < plan.Config.Price;
            if (cannotRenew && plan.State.CycleEnd > now && plan.State.CycleEnd <= now.AddDays(plan.Config.ExpiryWarningDays))
            {
                Add(plan, events, current, "expiring", new PlanEvent
                {
                    Type = Expiring,
                    Title = "Plan ends soon",
                    Message = plan.Config.Cycle.RenewsAutomatically
                        ? $"{plan.Config.Name} renews on {PlanCalendar.ToLocal(plan.State.CycleEnd.Value, PlanCalendar.GetTimeZone(plan.Config)):yyyy-MM-dd HH:mm}, but the credit is lower than its price."
                        : $"{plan.Config.Name} ends on {PlanCalendar.ToLocal(plan.State.CycleEnd.Value, PlanCalendar.GetTimeZone(plan.Config)):yyyy-MM-dd HH:mm} and does not renew by itself."
                });
            }

            if (plan.State.Sync.Failures >= FailuresBeforeEvent)
            {
                Add(plan, events, current, "sync", new PlanEvent
                {
                    Type = SyncFailed,
                    Title = "Balance check keeps failing",
                    Message = $"{plan.Config.Name}: the last {plan.State.Sync.Failures} balance checks failed. {plan.State.Sync.Message}",
                    Code = plan.State.Sync.Code
                });
            }

            if (plan.Config.Cycle.Type == PlanCycleTypeEnum.None) plan.State.Notified.RemoveAll(key => !current.Contains(key) && !key.StartsWith("difference:") && !key.StartsWith("low:") && !key.StartsWith("out:"));
            return events;
        }

        public static bool UpgradeKeys(PlanData plan)
        {
            var keys = plan.State.Notified.Select(key =>
            {
                var parts = key.Split(':');
                if (parts[0] != "out" || parts.Length < 2 || parts.Any(p => p is "paid" or "refused" or "credit") || !Enum.TryParse<PlanServiceEnum>(parts[1], out var service)) return key;

                bool isPaid = PlanEngine.IsPayAsYouGoAllowed(plan.Config, service) && PlanEngine.GetUsableBundles(plan.Config, service).Count > 0;
                string start = string.Join(":", parts.Where(p => p != "off"));
                return isPaid ? $"{start}:paid" : parts.Contains("off") ? $"{start}:refused:off" : $"{start}:refused";
            }).Distinct().ToList();
            if (keys.SequenceEqual(plan.State.Notified)) return false;

            plan.State.Notified = keys;
            return true;
        }

        public static void Rearm(PlanData plan, DateTime now)
        {
            if (plan.State.Notified.Count == 0) return;

            var actual = PlanEngine.GetUsed(plan, now);
            plan.State.Notified.RemoveAll(key =>
            {
                var parts = key.Split(':');
                return parts[0] switch
                {
                    "low" => parts.Length == 3 && int.TryParse(parts[2], out int level) && IsClearlyBelow(actual, parts[1], level),
                    "out" => parts.Length > 1 && Enum.TryParse<PlanServiceEnum>(parts[1], out var service) && IsClearlyAvailable(actual, service, parts.Contains("local"), parts.Contains("credit"), now),
                    "expiring" => plan.State.CycleEnd == null || plan.State.CycleEnd > now.AddDays(plan.Config.ExpiryWarningDays),
                    "renewal" => !plan.State.IsRenewalUnconfirmed,
                    _ => false
                };
            });
        }

        private static bool IsClearlyBelow(PlanData actual, string bundleId, int level)
        {
            var balance = actual.State.Balances.FirstOrDefault(b => b.BundleId == bundleId);
            double? used = balance == null ? null : PlanView.GetUsedPercent(balance);
            return used == null || used <= level - Math.Min(RearmPercent, level / 2.0);
        }

        private static bool IsClearlyAvailable(PlanData actual, PlanServiceEnum service, bool isLocalKey, bool isCreditKey, DateTime now)
        {
            var use = new PlanUse { Service = service, Country = actual.HomeCountry };
            var bundles = isLocalKey ? PlanEngine.GetCoveringBundles(actual, use) : PlanEngine.GetUsableBundles(actual.Config, service);
            if (bundles.Count == 0 && isLocalKey) return true;
            if (bundles.Any(b => HasEnoughLeft(actual, service, b, now))) return true;
            if (bundles.Count > 0 && !isCreditKey) return false;

            long needed = service switch
            {
                PlanServiceEnum.Calls => RearmUnits * 60,
                PlanServiceEnum.Sms => RearmUnits,
                _ => (long)RearmUnits * actual.Config.DataUnitBase * actual.Config.DataUnitBase
            };
            return PlanEngine.Probe(actual, use, now, needed) == null;
        }

        private static bool HasEnoughLeft(PlanData actual, PlanServiceEnum service, PlanBundle bundle, DateTime now)
        {
            var balance = PlanEngine.GetBalance(actual, bundle.Id);
            if (PlanEngine.IsBundleExpired(actual, balance, now)) return false;

            long? remaining = PlanEngine.GetRemaining(balance);
            if (remaining == null) return true;

            long left = remaining.Value - (service == PlanServiceEnum.Data ? PlanEngine.GetDataMargin(actual) : 0);
            long total = Math.Max((balance.Amount ?? 0) + balance.RolledOver, remaining.Value);
            return left >= PlanView.GetBlock(bundle) && left * 100m >= (decimal)total * RearmPercent;
        }

        public static PlanEvent? GetDifference(PlanData plan, PlanBundle bundle, long? counted, long reported)
        {
            if (counted == null) return null;

            long minimum = bundle.Kind switch
            {
                PlanBundleKindEnum.Minutes => 5 * 60,
                PlanBundleKindEnum.Sms => 5,
                _ => 50L * plan.Config.DataUnitBase * plan.Config.DataUnitBase
            };
            long total = PlanEngine.GetBalance(plan, bundle.Id).Amount ?? 0;
            string key = $"difference:{bundle.Id}";
            if (Math.Abs(counted.Value - reported) <= Math.Max(minimum, total / 10) || plan.State.Notified.Contains(key)) return null;

            plan.State.Notified.Add(key);
            return new PlanEvent
            {
                Type = Difference,
                Title = "The operator counts differently",
                Message = $"{plan.Config.Name}: {bundle.Name} should have {PlanView.Format(plan, bundle.Kind, counted.Value)} left by our count, but the operator says {PlanView.Format(plan, bundle.Kind, reported)}. The operator's number is used now.",
                BundleId = bundle.Id,
                BundleName = bundle.Name,
                Remaining = reported,
                Unit = PlanEngine.GetUnit(bundle.Kind)
            };
        }

        private static void AddLimit(PlanData plan, List<PlanEvent> events, HashSet<string> current, string key, PlanEvent item)
        {
            if (!plan.Config.IsEnabled)
            {
                current.Add(key);
                if (plan.State.Notified.Contains(key)) return;

                key += ":off";
                item.Severity = "warning";
                item.Code = null;
            }
            Add(plan, events, current, key, item);
        }

        private static void Add(PlanData plan, List<PlanEvent> events, HashSet<string> current, string key, PlanEvent item)
        {
            current.Add(key);
            if (plan.State.Notified.Contains(key)) return;
            plan.State.Notified.Add(key);
            events.Add(item);
        }
    }
}
