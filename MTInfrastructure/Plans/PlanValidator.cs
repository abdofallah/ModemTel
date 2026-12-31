using MTCore.Entities.Phone.Plan;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.App;
using PhoneNumbers;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Plans
{
    public static class PlanValidator
    {
        private const int MaxBundles = 20;
        private const int MaxRates = 30;
        private const int MaxMethods = 10;
        private const int MaxRules = 20;
        private const int MaxSteps = 10;
        private const decimal MaxAmount = 1000000;

        public static (string Code, string Message)? Validate(PlanConfig config)
        {
            Normalize(config);

            if (config.Name.Length is 0 or > 100) return ("INVALID_NAME", "Enter a name of up to 100 characters");
            if (config.Price < 0 || config.Price > MaxAmount) return ("INVALID_PRICE", "The price must be from 0 to 1000000");
            if (config.Currency.Length > 0 && !Regex.IsMatch(config.Currency, "^[A-Z]{3}$")) return ("INVALID_PRICE", "The currency must have three letters, such as OMR");
            if (config.TimeZone != null && !TimeZoneInfo.TryFindSystemTimeZoneById(config.TimeZone, out _)) return ("INVALID_CYCLE", "This time zone is not known");

            string? problem = CheckCycle(config.Cycle);
            if (problem != null) return ("INVALID_CYCLE", problem);

            if (config.DataUnitBase != 1024 && config.DataUnitBase != 1000) return ("INVALID_BUNDLE", "1 GB must be 1024 MB or 1000 MB");
            problem = CheckBundles(config.Bundles);
            if (problem != null) return ("INVALID_BUNDLE", problem);

            if (!Enum.IsDefined(config.PayAsYouGo.Mode)) return ("INVALID_PAYG", "Choose how pay as you go works");
            if (config.PayAsYouGo.Mode == PayAsYouGoModeEnum.Main && config.Bundles.Count > 0) return ("INVALID_PAYG", "A pay as you go plan has no bundles. Use pay as you go after the bundles, or remove them");

            problem = CheckRates(config.Rates);
            if (problem != null) return ("INVALID_RATE", problem);

            if (config.WarningLevels.Count > 10 || config.WarningLevels.Any(l => l < 1 || l > 99)) return ("INVALID_WARNINGS", "Enter up to 10 warning levels from 1 to 99 percent");
            if (config.ExpiryWarningDays < 0 || config.ExpiryWarningDays > 60) return ("INVALID_WARNINGS", "The warning before the end must be from 0 to 60 days");
            if (config.DataMargin.Percent < 0 || config.DataMargin.Percent > 50 || config.DataMargin.Megabytes < 0 || config.DataMargin.Megabytes > MaxAmount)
                return ("INVALID_MARGIN", "The data margin must be from 0 to 50 percent and not negative");

            if (config.SyncMethods.Count > MaxMethods) return ("INVALID_SYNC", $"A plan can have up to {MaxMethods} balance checks");
            if (config.SyncMethods.GroupBy(m => m.Id).Any(g => g.Count() > 1)) return ("INVALID_SYNC", "Two balance checks have the same id");
            foreach (var method in config.SyncMethods)
            {
                problem = CheckMethod(method, config.Bundles);
                if (problem == null && method.Rules.Count == 0) problem = "Add at least one rule";
                if (problem != null) return ("INVALID_SYNC", $"{method.Name}: {problem}");
            }

            if (config.Schedule.EveryHours < 0 || config.Schedule.EveryHours > 720 || config.Schedule.AfterUses < 0 || config.Schedule.AfterUses > 10000)
                return ("INVALID_SCHEDULE", "Check every 1 to 720 hours, after 1 to 10000 uses, or use 0 to turn it off");
            if (config.WebhookUrl != null && !HttpUrl.IsValid(config.WebhookUrl)) return ("INVALID_WEBHOOK", "The webhook must be an http or https URL");

            var emails = AppSettingsManager.NormalizeEmails(config.NotifyEmails);
            if (emails == null) return ("INVALID_EMAILS", $"Enter up to {AppSettingsManager.MaxEmails} valid email addresses");
            config.NotifyEmails = emails;
            return null;
        }

        public static string? CheckMethod(PlanSyncMethod method, List<PlanBundle> bundles)
        {
            Normalize(method);
            if (method.Name.Length is 0 or > 100) return "Enter a name of up to 100 characters";
            if (!IsId(method.Id)) return "The id is not valid";

            if (method.Type == PlanSyncTypeEnum.Ussd)
            {
                if (method.Ussd == null || !UssdMessage.IsValidCode(method.Ussd.Code) || !method.Ussd.Code.EndsWith('#')) return "Enter a code that starts with * or # and ends with #";
                if (method.Ussd.Steps.Count > MaxSteps) return $"A menu can have up to {MaxSteps} steps";
                foreach (var step in method.Ussd.Steps)
                {
                    if (!IsAnswer(step.Answer)) return "An answer must be the number, * or # of an option";
                    if (step.Expect.Length is 0 or > 200) return $"Say which option the answer {step.Answer} must select";
                }
                var next = method.Ussd.NextPage;
                if (next != null && (!IsAnswer(next.Answer) || next.Expect.Length is 0 or > 200 || next.MaxPages < 1 || next.MaxPages > 10)) return "The next page needs an answer, the text of that option, and 1 to 10 pages";
            }
            else if (method.Type == PlanSyncTypeEnum.Sms)
            {
                if (method.Sms == null || !Regex.IsMatch(method.Sms.Number, @"^\+?\d{2,20}$")) return "Enter the number to send the SMS to";
                if (method.Sms.Text.Length is 0 or > 160 || method.Sms.Text.Any(char.IsControl)) return "Enter a text of up to 160 characters on one line";
                if (SmsParts.Count(method.Sms.Text) > 1) return "The text does not fit into one SMS. With characters like Arabic letters, one SMS has 70 characters";
                if (method.Sms.Sender.Length is 0 or > 50) return "Enter who the reply comes from";
                if (method.Sms.WaitSeconds < 10 || method.Sms.WaitSeconds > 300) return "Wait from 10 to 300 seconds for the reply";
            }
            else
            {
                return "Choose USSD or SMS";
            }

            if (method.Rules.Count > MaxRules) return $"A balance check can have up to {MaxRules} rules";
            foreach (var rule in method.Rules)
            {
                if (!Enum.IsDefined(rule.Target) || (rule.Unit != null && !Enum.IsDefined(rule.Unit.Value))) return "A rule has an unknown target or unit";
                bool needsBundle = rule.Target is PlanRuleTargetEnum.BundleLeft or PlanRuleTargetEnum.BundleUsed;
                var bundle = bundles.FirstOrDefault(b => b.Id == rule.BundleId);
                if ((needsBundle || rule.BundleId != null) && rule.Target != PlanRuleTargetEnum.Credit && bundle == null) return "A rule points to a bundle that is not in the plan";
                if (needsBundle && bundle!.IsUnlimited) return $"{bundle.Name} is unlimited, so it cannot have an amount rule";
                if (!Enum.IsDefined(rule.WhenMissing)) return "Choose what a missing line means";
                if (rule.WhenMissing == PlanRuleMissingEnum.Zero && (rule.Target != PlanRuleTargetEnum.BundleLeft || method.Type != PlanSyncTypeEnum.Ussd))
                {
                    return "Only the amount left of a bundle in a USSD menu can count as 0 when its line is missing";
                }
                string? problem = PlanRules.GetPatternError(rule);
                if (problem != null) return problem;
            }
            return null;
        }

        public static void Normalize(List<PlanBundle> bundles)
        {
            foreach (var bundle in bundles)
            {
                bundle.Id = NormalizeId(bundle.Id);
                bundle.Name = bundle.Name?.Trim() ?? string.Empty;
                bundle.Countries = NormalizeCountries(bundle.Countries);
                bundle.ExpiresAt = bundle.ExpiresAt?.ToUniversalTime();
                if (bundle.IsUnlimited) bundle.Amount = null;
                if (bundle.Kind == PlanBundleKindEnum.Data) bundle.Destinations = PlanDestinationsEnum.Any;
                else bundle.IsLimitedToApps = false;
                if (bundle.Destinations != PlanDestinationsEnum.Countries) bundle.Countries = new List<string>();
                if (bundle.Kind != PlanBundleKindEnum.Minutes)
                {
                    bundle.CountIncoming = false;
                    bundle.RoundingSeconds = 60;
                }
            }
        }

        public static string? CheckBundles(List<PlanBundle> bundles)
        {
            if (bundles.Count > MaxBundles) return $"A plan can have up to {MaxBundles} bundles";
            if (bundles.GroupBy(b => b.Id).Any(g => g.Count() > 1)) return "Two bundles have the same id";

            foreach (var bundle in bundles)
            {
                if (bundle.Name.Length is 0 or > 100) return "Every bundle needs a name of up to 100 characters";
                if (!IsId(bundle.Id)) return $"{bundle.Name}: the id is not valid";
                if (!Enum.IsDefined(bundle.Kind) || !Enum.IsDefined(bundle.Destinations)) return $"{bundle.Name}: choose what it contains and where it can be used";

                bool isUnitValid = bundle.Kind switch
                {
                    PlanBundleKindEnum.Minutes => bundle.Unit == PlanUnitEnum.Minutes,
                    PlanBundleKindEnum.Sms => bundle.Unit == PlanUnitEnum.Messages,
                    _ => bundle.Unit is PlanUnitEnum.MB or PlanUnitEnum.GB
                };
                if (!isUnitValid) return $"{bundle.Name}: the unit does not fit";
                if (bundle.Amount < 0 || bundle.Amount > MaxAmount) return $"{bundle.Name}: the amount must be from 0 to 1000000";
                if (bundle.RoundingSeconds < 1 || bundle.RoundingSeconds > 3600) return $"{bundle.Name}: round up to 1 to 3600 seconds";
                string? problem = CheckCountries(bundle.Destinations, bundle.Countries);
                if (problem != null) return $"{bundle.Name}: {problem}";
            }
            return null;
        }

        private static string? CheckCycle(PlanCycle cycle)
        {
            if (!Enum.IsDefined(cycle.Type)) return "Choose when the plan starts again";
            if (cycle.Type == PlanCycleTypeEnum.Monthly && (cycle.MonthDay < 1 || cycle.MonthDay > 31)) return "The day of the month must be from 1 to 31";
            if (cycle.Type != PlanCycleTypeEnum.Days) return null;
            if (cycle.Days < 1 || cycle.Days > 3650) return "The plan must last from 1 to 3650 days";
            return PlanCalendar.TryParseStart(cycle, out var start) && start.Year is > 2000 and < 2100 ? null : "Enter the start as a date such as 2026-12-30, with a time such as 21:20";
        }

        private static string? CheckRates(List<PlanRate> rates)
        {
            if (rates.Count > MaxRates) return $"A plan can have up to {MaxRates} prices";
            foreach (var rate in rates)
            {
                if (!Enum.IsDefined(rate.Service) || !Enum.IsDefined(rate.Destinations)) return "A price needs a service and a destination";
                if (rate.Price < 0 || rate.Price > MaxAmount) return "A price must be from 0 to 1000000";
                if (rate.RoundingSeconds < 1 || rate.RoundingSeconds > 3600) return "Round up to 1 to 3600 seconds";
                string? problem = CheckCountries(rate.Destinations, rate.Countries);
                if (problem != null) return problem;
            }
            return null;
        }

        private static string? CheckCountries(PlanDestinationsEnum destinations, List<string> countries)
        {
            if (destinations != PlanDestinationsEnum.Countries) return null;
            if (countries.Count == 0) return "choose at least one country";
            string? unknown = countries.FirstOrDefault(c => !PhoneNumberUtil.GetInstance().GetSupportedRegions().Contains(c));
            return unknown == null ? null : $"{unknown} is not a known country code";
        }

        private static void Normalize(PlanConfig config)
        {
            config.Name = config.Name?.Trim() ?? string.Empty;
            config.Currency = config.Currency?.Trim().ToUpperInvariant() ?? string.Empty;
            config.TimeZone = string.IsNullOrWhiteSpace(config.TimeZone) ? null : config.TimeZone.Trim();
            config.WebhookUrl = string.IsNullOrWhiteSpace(config.WebhookUrl) ? null : config.WebhookUrl.Trim();
            config.Cycle ??= new PlanCycle();
            config.PayAsYouGo ??= new PlanPayAsYouGo();
            config.DataMargin ??= new PlanDataMargin();
            config.Schedule ??= new PlanSchedule();
            config.Bundles = (config.Bundles ?? new List<PlanBundle>()).Where(b => b != null).ToList();
            config.Rates = (config.Rates ?? new List<PlanRate>()).Where(r => r != null).ToList();
            config.SyncMethods = (config.SyncMethods ?? new List<PlanSyncMethod>()).Where(m => m != null).ToList();
            config.WarningLevels = (config.WarningLevels ?? new List<int>()).Distinct().OrderBy(l => l).ToList();
            config.NotifyEmails ??= new List<string>();

            Normalize(config.Bundles);
            foreach (var rate in config.Rates)
            {
                if (rate.Service == PlanServiceEnum.Data) rate.Destinations = PlanDestinationsEnum.Any;
                rate.Countries = rate.Destinations == PlanDestinationsEnum.Countries ? NormalizeCountries(rate.Countries) : new List<string>();
            }
            foreach (var method in config.SyncMethods) Normalize(method);
        }

        private static void Normalize(PlanSyncMethod method)
        {
            method.Id = NormalizeId(method.Id);
            method.Name = method.Name?.Trim() ?? string.Empty;
            method.Rules = (method.Rules ?? new List<PlanSyncRule>()).Where(r => r != null).ToList();
            foreach (var rule in method.Rules)
            {
                rule.Id = NormalizeId(rule.Id);
                rule.BundleId = string.IsNullOrWhiteSpace(rule.BundleId) ? null : rule.BundleId.Trim();
                rule.Pattern ??= string.Empty;
                rule.DateFormat = string.IsNullOrWhiteSpace(rule.DateFormat) ? null : rule.DateFormat.Trim();
            }

            if (method.Ussd != null)
            {
                method.Ussd.Code = method.Ussd.Code?.Trim() ?? string.Empty;
                method.Ussd.Steps = (method.Ussd.Steps ?? new List<PlanUssdStep>()).Where(s => s != null).ToList();
                foreach (var step in method.Ussd.Steps)
                {
                    step.Answer = step.Answer?.Trim() ?? string.Empty;
                    step.Expect = step.Expect?.Trim() ?? string.Empty;
                }
                if (method.Ussd.NextPage != null)
                {
                    method.Ussd.NextPage.Answer = method.Ussd.NextPage.Answer?.Trim() ?? string.Empty;
                    method.Ussd.NextPage.Expect = method.Ussd.NextPage.Expect?.Trim() ?? string.Empty;
                }
            }
            if (method.Sms != null)
            {
                method.Sms.Number = Regex.Replace(method.Sms.Number ?? string.Empty, @"[\s().-]", string.Empty);
                method.Sms.Text = method.Sms.Text?.Trim() ?? string.Empty;
                method.Sms.Sender = method.Sms.Sender?.Trim() ?? string.Empty;
            }
        }

        private static List<string> NormalizeCountries(List<string>? countries)
        {
            return (countries ?? new List<string>()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim().ToUpperInvariant()).Distinct().ToList();
        }

        private static string NormalizeId(string? id)
        {
            return string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id.Trim();
        }

        private static bool IsId(string id)
        {
            return Regex.IsMatch(id, @"^[A-Za-z0-9-]{1,40}$");
        }

        private static bool IsAnswer(string answer)
        {
            return Regex.IsMatch(answer, @"^(\d{1,3}|\*|#)$");
        }
    }
}
