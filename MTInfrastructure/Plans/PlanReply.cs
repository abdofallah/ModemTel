using MTCore.Models.Phone.Plan;
using System.Text;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Plans
{
    public static class PlanReply
    {
        private static readonly Regex OptionLine = new Regex(@"^\s*(\d{1,3}|\*|#)\s*[.):-](?:\s+|(?=\D))(\S.*?)\s*$");
        private static readonly string[] NavigationAnswers = { "*", "#", "0", "00" };

        public static List<PlanMenuOptionModel> GetOptions(string page)
        {
            return page.Split('\n')
                .Select(line => OptionLine.Match(line))
                .Where(match => match.Success)
                .Select(match => new PlanMenuOptionModel { Answer = match.Groups[1].Value, Label = match.Groups[2].Value })
                .ToList();
        }

        public static bool IsExpected(string page, string answer, string expectedLabel, string? pageText = null)
        {
            string expected = Normalize(expectedLabel);
            if (expected.Length == 0) return false;

            var options = GetOptions(page).Where(o => o.Answer == answer).ToList();
            if (options.Count != 1 || Normalize(options[0].Label) != expected) return false;

            return string.IsNullOrWhiteSpace(pageText) || Normalize(page).Contains(Normalize(pageText));
        }

        public static bool HasMorePages(string page, string? nextAnswer)
        {
            return GetOptions(page).Any(o => o.Answer == "*" || o.Answer == nextAnswer);
        }

        public static bool IsSamePage(string a, string b)
        {
            return Normalize(a) == Normalize(b);
        }

        public static string Join(IEnumerable<string> pages)
        {
            var joined = new StringBuilder();
            foreach (var page in pages)
            {
                var lines = page.Split('\n').ToList();
                while (lines.Count > 0 && (IsNavigation(lines[^1]) || lines[^1].Trim().Length == 0)) lines.RemoveAt(lines.Count - 1);
                joined.Append(string.Join("\n", lines.Where(line => !IsNavigation(line))));
            }
            return joined.ToString().Trim();
        }

        public static string JoinMessages(IReadOnlyList<string> messages, IReadOnlyList<bool>? canContinue = null)
        {
            var joined = new StringBuilder();
            for (int i = 0; i < messages.Count; i++)
            {
                if (i > 0 && (canContinue?[i - 1] == false || !IsFullPart(messages[i - 1]))) joined.Append('\n');
                joined.Append(messages[i]);
            }
            return joined.ToString().Trim();
        }

        public static string WithAsciiDigits(string text)
        {
            return string.Create(text.Length, text, (span, source) =>
            {
                for (int i = 0; i < source.Length; i++)
                {
                    char c = source[i];
                    span[i] = c is >= '\u0660' and <= '\u0669' ? (char)('0' + (c - '\u0660'))
                        : c is >= '\u06F0' and <= '\u06F9' ? (char)('0' + (c - '\u06F0'))
                        : c == '\u066B' ? '.' : c == '\u066C' ? ',' : c == '\u00A0' ? ' ' : c;
                }
            });
        }

        private static bool IsNavigation(string line)
        {
            var match = OptionLine.Match(line);
            return match.Success && NavigationAnswers.Contains(match.Groups[1].Value);
        }

        public static bool IsFullPart(string message)
        {
            return message.Length >= (message.All(char.IsAscii) ? 150 : 65);
        }

        public static bool IsSender(string sender, string expected)
        {
            return NormalizeSender(sender) == NormalizeSender(expected);
        }

        private static string NormalizeSender(string sender)
        {
            string value = Regex.Replace(sender, @"[\s().-]", string.Empty).ToUpperInvariant();
            return Regex.IsMatch(value, @"^\+?\d+$") ? value.TrimStart('+', '0') : value;
        }

        private static string Normalize(string text)
        {
            return Regex.Replace(WithAsciiDigits(text.Normalize(NormalizationForm.FormKC)), @"\s+", " ").Trim().ToUpperInvariant();
        }
    }
}
