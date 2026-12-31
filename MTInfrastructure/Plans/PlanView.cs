using MTCore.Entities.Phone.Plan;
using MTCore.Models.Phone.Plan;
using System.Globalization;

namespace MTInfrastructure.Plans
{
    public static class PlanStatus
    {
        public const string Fine = "Fine";
        public const string Low = "Low";
        public const string Stopped = "Stopped";
        public const string NotLimited = "NotLimited";
        public const string NotIncluded = "NotIncluded";
        public const string Off = "Off";
    }

    public static class PlanView
    {
        public static PlanStateModel Build(PlanData plan, DateTime now, bool isRunning)
        {
            plan = PlanEngine.GetUsed(plan, now);
            var state = new PlanStateModel
            {
                CycleStart = plan.State.CycleStart,
                CycleEnd = plan.State.CycleEnd,
                DaysLeft = plan.State.CycleEnd == null ? null : (int)Math.Max(0, Math.Ceiling((plan.State.CycleEnd.Value - now).TotalDays)),
                IsExpired = PlanEngine.IsExpired(plan, now),
                IsRenewalUnconfirmed = plan.State.IsRenewalUnconfirmed,
                Calls = BuildService(plan, PlanServiceEnum.Calls, now),
                Sms = BuildService(plan, PlanServiceEnum.Sms, now),
                Data = BuildService(plan, PlanServiceEnum.Data, now),
                Bundles = plan.Config.Bundles.Select(b => BuildBundle(plan, b, now)).ToList(),
                Credit = plan.State.Credit,
                Currency = plan.Config.Currency,
                Spent = plan.State.SpentInCycle,
                Sync = new PlanSyncStateModel
                {
                    IsRunning = isRunning,
                    LastSuccessAt = plan.State.Sync.LastSuccessAt,
                    LastAttemptAt = plan.State.Sync.LastAttemptAt,
                    Code = plan.State.Sync.Code,
                    Message = plan.State.Sync.Message,
                    Failures = plan.State.Sync.Failures,
                    IsPartial = plan.State.Sync.IsPartial
                }
            };

            var services = new[] { state.Calls, state.Sms, state.Data };
            var worst = services.FirstOrDefault(s => s.Status == PlanStatus.Stopped)
                ?? services.FirstOrDefault(s => s.Status == PlanStatus.Low)
                ?? services.FirstOrDefault(s => s.Status == PlanStatus.Fine);

            if (!plan.Config.IsEnabled)
            {
                state.Status = PlanStatus.Off;
                state.Message = "The plan is switched off. Usage is counted, but nothing is stopped.";
            }
            else if (plan.State.IsRenewalUnconfirmed)
            {
                state.Status = services.Any(s => s.Status == PlanStatus.Stopped) ? PlanStatus.Stopped : PlanStatus.Low;
                state.Message = "The renewal is not confirmed, so the bundles are not used. Check the balance, or confirm that the plan has renewed.";
            }
            else if (worst == null)
            {
                state.Status = PlanStatus.NotLimited;
                state.Message = "Nothing is being limited, because no amounts are known yet.";
            }
            else
            {
                state.Status = worst.Status;
                state.Message = worst.Status == PlanStatus.Fine ? "Everything is fine." : worst.Message;
                if (worst.Status == PlanStatus.Fine && !plan.Config.Cycle.RenewsAutomatically && state.DaysLeft <= plan.Config.ExpiryWarningDays)
                {
                    state.Status = PlanStatus.Low;
                    state.Message = $"The plan ends in {Count(state.DaysLeft ?? 0, "day")} and does not renew by itself.";
                }
            }
            return state;
        }

        public static PlanServiceStateModel BuildService(PlanData plan, PlanServiceEnum service, DateTime now)
        {
            var state = BuildLimits(plan, service, now);
            if (state.Status is not (PlanStatus.Stopped or PlanStatus.NotIncluded) && !state.IsPayAsYouGo) state = AddLocal(plan, service, state, now);
            if (plan.Config.IsEnabled || state.Status is not (PlanStatus.Stopped or PlanStatus.NotIncluded)) return state;

            string reason = state.Status == PlanStatus.Stopped ? state.Message : $"{(service switch { PlanServiceEnum.Calls => "Calls are", PlanServiceEnum.Sms => "SMS are", _ => "Data is" })} not part of this plan";
            state.Status = state.Status == PlanStatus.Stopped ? PlanStatus.Low : PlanStatus.NotLimited;
            state.Code = null;
            state.Message = $"{reason}. Nothing is stopped, because the plan is switched off.";
            return state;
        }

        public static PlanServiceStateModel? BuildLocal(PlanData plan, PlanServiceEnum service, DateTime now)
        {
            if (service == PlanServiceEnum.Data) return null;

            var use = new PlanUse { Service = service, Country = plan.HomeCountry };
            var bundles = PlanEngine.GetCoveringBundles(plan, use);
            if (bundles.Count == 0 || GetOpenBundles(plan, bundles, now).Count > 0) return null;

            bool isCalls = service == PlanServiceEnum.Calls;
            string name = isCalls ? "local calls" : "local SMS";
            bool isEnded = bundles.All(b => PlanEngine.IsBundleExpired(plan, PlanEngine.GetBalance(plan, b.Id), now));
            string? code = PlanEngine.Probe(plan, use, now);

            string reason = $"{(isCalls ? "The minutes for local calls" : "The local SMS")} {(isEnded ? "have ended" : "are used up")}";
            if (code == PlanCodes.CreditExhausted) reason += ", and so is the credit";
            string result = code != null
                ? plan.Config.IsEnabled ? $", so {name} are refused." : ". Nothing is stopped, because the plan is switched off."
                : $", so {name} use the credit. " + (plan.State.Credit == null ? "The credit is not known, so this is not limited."
                    : !plan.Config.Rates.Any(r => r.Service == service && r.Price > 0) ? "No price is set, so this is not limited."
                    : $"{Number(plan.State.Credit.Value)} {plan.Config.Currency} credit left.");
            var state = New(PlanStatus.Low, code, reason + result);
            state.LocalUsedUp = code == null ? "Credit" : plan.Config.IsEnabled ? "Refused" : "NotStopped";
            return state;
        }

        private static PlanServiceStateModel AddLocal(PlanData plan, PlanServiceEnum service, PlanServiceStateModel state, DateTime now)
        {
            var bundles = PlanEngine.GetUsableBundles(plan.Config, service);
            if (service == PlanServiceEnum.Data || bundles.Count == 0) return state;

            var local = BuildLocal(plan, service, now);
            if (local != null)
            {
                var open = GetOpenBundles(plan, bundles, now);
                string others = open.Any(b => b.IsUnlimited) ? "Other countries are unlimited."
                    : open.Any(b => PlanEngine.GetRemaining(PlanEngine.GetBalance(plan, b.Id)) == null) ? "The amount left for other countries is not known."
                    : $"{Format(plan, PlanEngine.GetKind(service), open.Sum(b => PlanEngine.GetAvailable(plan, PlanEngine.GetBalance(plan, b.Id))))} left for other countries.";
                local.Message += $" {others}";
                if (!plan.Config.IsEnabled) local.Code = null;
                return local;
            }

            var use = new PlanUse { Service = service, Country = plan.HomeCountry };
            if (PlanEngine.GetCoveringBundles(plan, use).Count > 0) return state;

            string result = PlanEngine.Probe(plan, use, now) == null ? " and use the credit" : plan.Config.IsEnabled ? " and will be refused" : string.Empty;
            state.Message += $" {(service == PlanServiceEnum.Calls ? "Local calls" : "Local SMS")} are not part of this plan{result}.";
            return state;
        }

        private static List<PlanBundle> GetOpenBundles(PlanData plan, List<PlanBundle> bundles, DateTime now)
        {
            return bundles.Where(b =>
            {
                var balance = PlanEngine.GetBalance(plan, b.Id);
                return !PlanEngine.IsBundleExpired(plan, balance, now) && PlanEngine.GetAvailable(plan, balance) >= GetBlock(b);
            }).ToList();
        }

        public static PlanServiceStateModel BuildLimits(PlanData plan, PlanServiceEnum service, DateTime now)
        {
            var kind = PlanEngine.GetKind(service);
            string name = service switch { PlanServiceEnum.Calls => "Calls", PlanServiceEnum.Sms => "SMS", _ => "Data" };
            string nameAre = service == PlanServiceEnum.Data ? "Data is" : $"{name} are";
            var bundles = PlanEngine.GetUsableBundles(plan.Config, service);
            bool isPayAsYouGo = PlanEngine.IsPayAsYouGoAllowed(plan.Config, service);

            if (bundles.Count == 0)
            {
                if (isPayAsYouGo) return BuildPayAsYouGo(plan, service, name, false, now);
                return plan.Config.Bundles.Count == 0
                    ? New(PlanStatus.NotLimited, null, $"{nameAre} not limited, because the plan has no amounts.")
                    : New(PlanStatus.NotIncluded, PlanCodes.NotCovered, $"{nameAre} not part of this plan and will be refused.");
            }

            var usable = bundles.Where(b => !PlanEngine.IsBundleExpired(plan, PlanEngine.GetBalance(plan, b.Id), now)).ToList();
            var open = GetOpenBundles(plan, bundles, now);
            bool isOpenEnded = open.Any(b => PlanEngine.GetAvailable(plan, PlanEngine.GetBalance(plan, b.Id)) == long.MaxValue);
            if (kind == PlanBundleKindEnum.Data && plan.Config.IsEnabled && !isPayAsYouGo && !isOpenEnded
                && open.Sum(b => PlanEngine.GetAvailable(plan, PlanEngine.GetBalance(plan, b.Id))) <= PlanEngine.GetDataMargin(plan))
            {
                open.Clear();
            }

            if (open.Count == 0)
            {
                if (isPayAsYouGo) return BuildPayAsYouGo(plan, service, name, true, now);
                string code = usable.Count == 0 ? PlanCodes.Expired : service switch
                {
                    PlanServiceEnum.Calls => PlanCodes.MinutesExhausted,
                    PlanServiceEnum.Sms => PlanCodes.SmsExhausted,
                    _ => PlanCodes.DataExhausted
                };
                return New(PlanStatus.Stopped, code, usable.Count == 0 && plan.State.IsRenewalUnconfirmed ? "The renewal of the plan is not confirmed" : GetRefusal(code));
            }

            if (open.Any(b => !b.IsUnlimited && PlanEngine.GetRemaining(PlanEngine.GetBalance(plan, b.Id)) == null))
            {
                return New(PlanStatus.NotLimited, null, $"{nameAre} not limited, because an amount is not known yet. Check the balance or type it in.");
            }

            var low = bundles.FirstOrDefault(b => plan.Config.WarningLevels.Count > 0 && GetUsedPercent(PlanEngine.GetBalance(plan, b.Id)) >= plan.Config.WarningLevels[0]);
            if (low != null)
            {
                return New(PlanStatus.Low, null, $"{low.Name} is running low: {Format(plan, kind, PlanEngine.GetRemaining(PlanEngine.GetBalance(plan, low.Id)) ?? 0)} left.");
            }
            return New(PlanStatus.Fine, null, isOpenEnded ? $"{nameAre} unlimited." : $"{Format(plan, kind, open.Sum(b => PlanEngine.GetAvailable(plan, PlanEngine.GetBalance(plan, b.Id))))} left.");
        }

        public static double? GetUsedPercent(PlanBalance balance)
        {
            long? remaining = PlanEngine.GetRemaining(balance);
            if (balance.Amount == null || remaining == null) return null;

            long total = Math.Max(balance.Amount.Value + balance.RolledOver, remaining.Value);
            return total == 0 ? 100 : Math.Round((total - remaining.Value) * 100.0 / total, 1);
        }

        public static string Format(PlanData plan, PlanBundleKindEnum kind, long amount)
        {
            decimal unit = plan.Config.DataUnitBase;
            return kind switch
            {
                PlanBundleKindEnum.Minutes => Count(amount / 60m, "minute"),
                PlanBundleKindEnum.Sms => $"{amount} SMS",
                _ => amount >= unit * unit * unit ? $"{Number(amount / (unit * unit * unit))} GB" : $"{Number(amount / (unit * unit))} MB"
            };
        }

        public static string GetRefusal(string code)
        {
            return code switch
            {
                PlanCodes.MinutesExhausted => "The minutes of the plan are used up",
                PlanCodes.SmsExhausted => "The SMS of the plan are used up",
                PlanCodes.DataExhausted => "The data of the plan is used up",
                PlanCodes.Expired => "The plan has ended",
                PlanCodes.CreditExhausted => "The credit on the SIM is used up",
                PlanCodes.NotCovered => "The plan does not include this, and pay as you go is off",
                _ => "The plan does not allow this"
            };
        }

        public static long GetBlock(PlanBundle bundle)
        {
            return bundle.Kind == PlanBundleKindEnum.Minutes ? Math.Max(1, bundle.RoundingSeconds) : 1;
        }

        private static PlanServiceStateModel BuildPayAsYouGo(PlanData plan, PlanServiceEnum service, string name, bool isAfterBundles, DateTime now)
        {
            string nameUse = service == PlanServiceEnum.Data ? "Data uses" : $"{name} use";
            PlanServiceStateModel state;
            bool hasPrice = plan.Config.Rates.Any(r => r.Service == service && r.Price > 0);
            if (plan.State.Credit == null || !hasPrice)
            {
                state = New(isAfterBundles ? PlanStatus.Low : PlanStatus.NotLimited, null, plan.State.Credit == null
                    ? $"{nameUse} pay as you go. The credit is not known, so nothing is being limited."
                    : $"{nameUse} pay as you go. No price is set, so nothing is being limited.");
            }
            else
            {
                var probe = new PlanUse { Service = service, Country = plan.HomeCountry };
                string? code = PlanEngine.Probe(plan, probe, now);
                state = code == null
                    ? New(isAfterBundles ? PlanStatus.Low : PlanStatus.Fine, null, $"{nameUse} pay as you go. {Number(plan.State.Credit.Value)} {plan.Config.Currency} credit left.")
                    : New(PlanStatus.Stopped, PlanCodes.CreditExhausted, GetRefusal(PlanCodes.CreditExhausted));
            }
            state.IsPayAsYouGo = true;
            return state;
        }

        private static PlanBundleStateModel BuildBundle(PlanData plan, PlanBundle bundle, DateTime now)
        {
            var balance = PlanEngine.GetBalance(plan, bundle.Id);
            long? remaining = PlanEngine.GetRemaining(balance);
            return new PlanBundleStateModel
            {
                Id = bundle.Id,
                Name = bundle.Name,
                Kind = bundle.Kind.ToString(),
                Unit = PlanEngine.GetUnit(bundle.Kind),
                IsUnlimited = bundle.IsUnlimited,
                IsLimitedToApps = bundle.IsLimitedToApps,
                Amount = balance.Amount,
                RolledOver = balance.RolledOver,
                Remaining = remaining,
                Used = balance.Amount == null || remaining == null ? null : Math.Max(0, balance.Amount.Value + balance.RolledOver - remaining.Value),
                UsedPercent = GetUsedPercent(balance),
                ExpiresAt = balance.ExpiresAt,
                IsExpired = PlanEngine.IsBundleExpired(plan, balance, now),
                CountedAtSync = balance.CountedAtSync,
                OperatorAtSync = balance.OperatorAtSync,
                SyncedAt = balance.SyncedAt
            };
        }

        private static string Count(decimal value, string unit)
        {
            return $"{Number(value)} {unit}{(value == 1 ? string.Empty : "s")}";
        }

        private static string Number(decimal value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static PlanServiceStateModel New(string status, string? code, string message)
        {
            return new PlanServiceStateModel { Status = status, Code = code, Message = message };
        }
    }
}
