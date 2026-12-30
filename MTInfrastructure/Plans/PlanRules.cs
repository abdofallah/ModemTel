using MTCore.Entities.Helpers;
using MTCore.Entities.Phone.Plan;
using MTCore.Models.Phone.Plan;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Plans
{
    public class PlanReading
    {
        public PlanValues Values { get; } = new PlanValues();
        public List<PlanRuleResultModel> Rules { get; } = new List<PlanRuleResultModel>();
        public string? Code { get; set; } = null;
        public string? Message { get; set; } = null;
    }

    public static class PlanRules
    {
        public const string NotMatched = "NOT_MATCHED";
        public const string Conflict = "CONFLICT";

        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);
        private static readonly string[] DateFormats = { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd" };
        private static readonly string[] SuggestedDateFormats =
        {
            "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm", "dd/MM/yyyy", "dd-MM-yyyy HH:mm:ss", "dd-MM-yyyy HH:mm", "dd-MM-yyyy", "dd.MM.yyyy", "yyyy/MM/dd", "dd MMM yyyy", "dd-MMM-yyyy"
        };

        public static string? GetPatternError(PlanSyncRule rule)
        {
            if (string.IsNullOrWhiteSpace(rule.Pattern) || rule.Pattern.Length > 500) return "Enter an expression of up to 500 characters";
            try
            {
                var groups = new Regex(rule.Pattern, Options, MatchTimeout).GetGroupNames();
                string? needed = rule.Target switch { PlanRuleTargetEnum.NothingActive => null, PlanRuleTargetEnum.Expiry => "date", _ => "value" };
                return needed == null || groups.Contains(needed) ? null : $"The expression needs a group named {needed}";
            }
            catch (ArgumentException ex)
            {
                return $"The expression is not valid: {ex.Message}";
            }
        }

        public static PlanReading Read(PlanConfig config, List<PlanSyncRule> rules, string text, Dictionary<string, long>? totals = null)
        {
            var reading = new PlanReading();
            string source = PlanReply.WithAsciiDigits(text);
            var emptied = new HashSet<string>();
            var missing = new List<(PlanSyncRule rule, PlanRuleResultModel result)>();

            foreach (var rule in rules)
            {
                var result = new PlanRuleResultModel { RuleId = rule.Id };
                reading.Rules.Add(result);

                var match = Find(rule.Pattern, source, rule.Target == PlanRuleTargetEnum.NothingActive, out string? problem);
                if (match != null) problem = Apply(config, rule, match, result, reading, emptied, totals);
                if (problem != null)
                {
                    result.IsFound = false;
                    result.Message = problem;
                    if (rule.IsRequired && rule.Target != PlanRuleTargetEnum.NothingActive) missing.Add((rule, result));
                }
            }

            foreach (var bundleId in emptied)
            {
                if (reading.Values.Remaining.TryGetValue(bundleId, out long left) && left != 0) SetConflict(reading);
                reading.Values.Remaining[bundleId] = 0;
            }

            var unresolved = missing.Where(m => m.rule.BundleId == null || !emptied.Contains(m.rule.BundleId)).ToList();
            if (reading.Code == null && (unresolved.Count > 0 || (rules.Count > 0 && reading.Rules.All(r => !r.IsFound))))
            {
                reading.Code = NotMatched;
                reading.Message = "The reply does not contain everything the rules look for";
            }
            return reading;
        }

        public static bool Merge(PlanValues target, PlanValues source)
        {
            foreach (var (bundleId, value) in source.Remaining)
            {
                if (target.Remaining.TryGetValue(bundleId, out long existing) && existing != value) return false;
                target.Remaining[bundleId] = value;
            }
            foreach (var (bundleId, value) in source.BundleExpiry)
            {
                if (target.BundleExpiry.TryGetValue(bundleId, out var existing) && !IsClose(existing, value)) return false;
                target.BundleExpiry[bundleId] = value;
            }
            if (source.Credit != null && target.Credit != null && source.Credit != target.Credit) return false;
            if (source.PlanExpiry != null && target.PlanExpiry != null && !IsClose(source.PlanExpiry.Value, target.PlanExpiry.Value)) return false;

            target.Credit ??= source.Credit;
            target.PlanExpiry ??= source.PlanExpiry;
            return true;
        }

        public static FunctionReturnResult<PlanRuleSuggestionModel> Suggest(PlanRuleSuggestRequestModel request)
        {
            var result = new FunctionReturnResult<PlanRuleSuggestionModel>();
            if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 10000 || request.Start < 0 || request.Length < 1
                || request.Start > request.Text.Length - request.Length || !Enum.IsDefined(request.Target))
            {
                result.Code = "SuggestPlanRule:INVALID";
                result.Message = "Select the value inside the reply";
                return result;
            }

            result.Data = Suggest(request.Text, request.Start, request.Length, request.Target, request.Kind);
            result.Success = result.Data != null;
            if (!result.Success)
            {
                result.Code = "SuggestPlanRule:NOT_POSSIBLE";
                result.Message = "No rule could be made from this selection. Select only the number or the date, or write the rule yourself";
            }
            return result;
        }

        public static PlanRuleSuggestionModel? Suggest(string text, int start, int length, PlanRuleTargetEnum target, PlanBundleKindEnum? kind)
        {
            string source = PlanReply.WithAsciiDigits(text);
            string selected = source.Substring(start, length);
            int trimmed = selected.Length - selected.TrimStart().Length;
            start += trimmed;
            selected = selected.Trim();
            if (selected.Length == 0) return null;

            var suggestion = new PlanRuleSuggestionModel();
            string value;
            int end = start + selected.Length;

            if (target == PlanRuleTargetEnum.NothingActive)
            {
                suggestion.Pattern = Generalize(selected);
                suggestion.Preview = selected;
                return Find(suggestion.Pattern, source, true, out _) == null ? null : suggestion;
            }

            if (target == PlanRuleTargetEnum.Expiry)
            {
                if (!TryParseDate(selected, null, out _))
                {
                    suggestion.DateFormat = SuggestedDateFormats.FirstOrDefault(f => TryParseDate(selected, f, out _));
                    if (suggestion.DateFormat == null) return null;
                }
                value = $"(?<date>{Regex.Replace(Regex.Escape(selected), @"\d+|[A-Za-z]+", m => char.IsDigit(m.Value[0]) ? $@"\d{{{m.Value.Length}}}" : "[A-Za-z]+")})";
                suggestion.Preview = selected;
            }
            else
            {
                if (!Regex.IsMatch(selected, @"^\d[\d.,]*$") || !TryParseNumber(selected, out _)) return null;
                value = @"(?<value>\d[\d.,]*)";
                suggestion.Preview = selected;

                var unit = Regex.Match(source.Substring(end), @"^\s*(\p{L}+)");
                if (target != PlanRuleTargetEnum.Credit)
                {
                    var bundleKind = kind ?? PlanBundleKindEnum.Minutes;
                    if (unit.Success && GetUnitFactor(unit.Groups[1].Value, bundleKind, 1024) != null)
                    {
                        value += @"\s*(?<unit>\p{L}+)";
                        suggestion.Preview = $"{selected} {unit.Groups[1].Value}";
                    }
                    else
                    {
                        suggestion.Unit = bundleKind switch { PlanBundleKindEnum.Data => PlanUnitEnum.MB, PlanBundleKindEnum.Sms => PlanUnitEnum.Messages, _ => PlanUnitEnum.Minutes };
                        suggestion.Preview = $"{selected} {suggestion.Unit}";
                    }
                }
            }

            int contextStart = start;
            for (int lines = 0; lines < 6; lines++)
            {
                contextStart = contextStart <= 1 ? 0 : source.LastIndexOf('\n', contextStart - 2) + 1;
                string context = source.Substring(contextStart, start - contextStart);
                if (context.Any(char.IsLetter))
                {
                    suggestion.Pattern = $@"{Generalize(context)}\s*{value}";
                    var match = suggestion.Pattern.Length > 500 ? null : Find(suggestion.Pattern, source, false, out _);
                    var group = match?.Groups[target == PlanRuleTargetEnum.Expiry ? "date" : "value"];
                    if (group != null && group.Index == start && group.Value.TrimEnd('.', ',') == selected.TrimEnd('.', ',')) return suggestion;
                }
                if (contextStart == 0) break;
            }
            return null;
        }

        public static bool TryParseNumber(string text, out decimal number)
        {
            string value = text.Trim().TrimEnd('.', ',');
            int comma = value.LastIndexOf(',');
            int point = value.LastIndexOf('.');
            if (comma >= 0 && point >= 0)
            {
                value = comma > point ? value.Replace(".", "").Replace(',', '.') : value.Replace(",", "");
            }
            else if (comma >= 0)
            {
                value = Regex.IsMatch(value, @"^\d{1,3}(,\d{3})+$") ? value.Replace(",", "") : value.Replace(',', '.');
            }
            else if (value.Count(c => c == '.') > 1)
            {
                value = value.Replace(".", "");
            }
            return decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number);
        }

        private static Match? Find(string pattern, string text, bool allowSeveral, out string? problem)
        {
            problem = null;
            try
            {
                var match = Regex.Match(text, pattern, Options, MatchTimeout);
                if (!match.Success)
                {
                    problem = "Not found in the reply";
                    return null;
                }
                if (!allowSeveral && match.NextMatch().Success)
                {
                    problem = "Fits more than one place in the reply. Add more of the text before the value";
                    return null;
                }
                return match;
            }
            catch (RegexMatchTimeoutException)
            {
                problem = "The expression takes too long. Make it simpler";
                return null;
            }
        }

        private static string? Apply(PlanConfig config, PlanSyncRule rule, Match match, PlanRuleResultModel result, PlanReading reading, HashSet<string> emptied, Dictionary<string, long>? totals)
        {
            if (rule.Target == PlanRuleTargetEnum.NothingActive)
            {
                foreach (var id in rule.BundleId == null ? config.Bundles.Select(b => b.Id) : new[] { rule.BundleId }) emptied.Add(id);
                SetFound(result, match, match.Value.Trim());
                return null;
            }

            if (rule.Target == PlanRuleTargetEnum.Expiry)
            {
                var date = match.Groups["date"];
                if (!date.Success || !TryParseDate(date.Value, rule.DateFormat, out var local)) return $"'{date.Value}' is not a date in the expected format";

                DateTime utc = PlanCalendar.ToUtc(local, PlanCalendar.GetTimeZone(config));
                var expiry = new PlanValues();
                if (rule.BundleId == null) expiry.PlanExpiry = utc;
                else expiry.BundleExpiry[rule.BundleId] = utc;
                if (!Merge(reading.Values, expiry)) SetConflict(reading);
                SetFound(result, date, date.Value.Trim());
                return null;
            }

            var value = match.Groups["value"];
            if (!value.Success || !TryParseNumber(value.Value, out decimal number)) return $"'{value.Value}' is not a number";

            var values = new PlanValues();
            if (rule.Target == PlanRuleTargetEnum.Credit)
            {
                values.Credit = number;
                SetFound(result, value, $"{value.Value} {config.Currency}".Trim());
            }
            else
            {
                var bundle = config.Bundles.FirstOrDefault(b => b.Id == rule.BundleId);
                if (bundle == null) return "The rule does not belong to a bundle of this plan";

                string unit = match.Groups["unit"].Success ? match.Groups["unit"].Value : (rule.Unit ?? DefaultUnit(bundle.Kind))?.ToString() ?? string.Empty;
                decimal? factor = GetUnitFactor(unit, bundle.Kind, config.DataUnitBase);
                if (factor == null) return unit.Length == 0 ? "The unit is missing. Choose MB or GB" : $"The unit '{unit}' does not fit this bundle";
                if (number > 1000000000) return "The number is too large";

                long amount = (long)Math.Floor(number * factor.Value);
                if (rule.Target == PlanRuleTargetEnum.BundleUsed)
                {
                    long? total = totals != null && totals.TryGetValue(bundle.Id, out long known) ? known : PlanEngine.GetAmount(config, bundle);
                    if (total == null) return "The bundle needs an amount before the used part can be subtracted";
                    amount = Math.Max(0, total.Value - amount);
                }
                values.Remaining[bundle.Id] = amount;
                SetFound(result, value, $"{value.Value} {unit}".Trim());
            }

            if (!Merge(reading.Values, values)) SetConflict(reading);
            return null;
        }

        private static decimal? GetUnitFactor(string unit, PlanBundleKindEnum kind, int dataUnitBase)
        {
            string value = unit.Trim().ToLowerInvariant();
            if (value.Length == 0) return null;

            if (kind == PlanBundleKindEnum.Data)
            {
                decimal size = dataUnitBase;
                if (value is "kb" or "kib" || value.StartsWith("kilob")) return size;
                if (value is "mb" or "mbs" or "mib" || value.StartsWith("mega") || value.StartsWith("\u0645\u064A\u062C")) return size * size;
                if (value is "gb" or "gbs" or "gib" || value.StartsWith("giga") || value.StartsWith("\u062C\u064A\u062C")) return size * size * size;
                return null;
            }
            if (kind == PlanBundleKindEnum.Minutes)
            {
                if (value == "m" || value.StartsWith("min") || value.StartsWith("\u062F\u0642\u064A\u0642") || value.StartsWith("\u062F\u0642\u0627\u0626\u0642")) return 60;
                if (value == "s" || value.StartsWith("sec")) return 1;
                return null;
            }
            return value.StartsWith("sms") || value.StartsWith("msg") || value.StartsWith("mess") || value.StartsWith("\u0631\u0633\u0627") ? 1 : null;
        }

        private static PlanUnitEnum? DefaultUnit(PlanBundleKindEnum kind)
        {
            return kind switch { PlanBundleKindEnum.Minutes => PlanUnitEnum.Minutes, PlanBundleKindEnum.Sms => PlanUnitEnum.Messages, _ => null };
        }

        private static bool TryParseDate(string text, string? format, out DateTime date)
        {
            string value = Regex.Replace(text.Trim(), @"\s+", " ");
            var formats = string.IsNullOrWhiteSpace(format) ? DateFormats : new[] { format };
            return DateTime.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date) && date.Year is > 2000 and < 2100;
        }

        private static string Generalize(string text)
        {
            var words = text.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(word => string.Concat(Regex.Split(word, @"(\d[\d.,:]*)").Select(part => part.Length > 0 && char.IsDigit(part[0]) ? @"\d[\d.,:]*" : Regex.Escape(part))));
            return string.Join(@"\s*", words);
        }

        private static bool IsClose(DateTime a, DateTime b)
        {
            return (a - b).Duration() <= TimeSpan.FromMinutes(5);
        }

        private static void SetConflict(PlanReading reading)
        {
            reading.Code = Conflict;
            reading.Message = "Two rules found different values for the same thing";
        }

        private static void SetFound(PlanRuleResultModel result, Capture place, string value)
        {
            result.IsFound = true;
            result.Value = value;
            result.Start = place.Index;
            result.Length = place.Length;
        }
    }
}
