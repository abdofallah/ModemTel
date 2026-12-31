using System.Text.RegularExpressions;

namespace MTInfrastructure.Helpers
{
    public static class KeyPressMask
    {
        private const string Hidden = "(hidden)";
        private static readonly Regex SentKey = new Regex(@"(\+VTS\s*=)[^\r\n]*", RegexOptions.IgnoreCase);
        private static readonly Regex ReceivedKey = new Regex(@"(\+(?:RXDTMF|DTMF|QTONEDET)\s*:)[^\r\n]*", RegexOptions.IgnoreCase);
        private static readonly Regex SmsData = new Regex(@"(?<![0-9A-Fa-f])[0-9A-Fa-f]{24,}(?![0-9A-Fa-f])");
        private static readonly Regex PlainResult = new Regex(@"^(OK|ERROR|\+CM[ES] ERROR: [A-Za-z0-9 ]+|NO CARRIER|NO REPLY|ABORTED|PORT CLOSED|WRITE FAILED|NATIVERROR: -?\d+)$");

        public static string Hide(string text)
        {
            text = ReceivedKey.Replace(SentKey.Replace(text, $"$1{Hidden}"), $"$1 {Hidden}");
            return SmsData.Replace(text, Hidden);
        }

        public static string DescribeResponse(IEnumerable<string> lines, bool isPrivate)
        {
            return string.Join("\n", isPrivate ? lines.Select(line => PlainResult.IsMatch(line) ? line : Hidden) : lines);
        }

        public static string Count(int keys)
        {
            return keys == 1 ? "1 key press" : $"{keys} key presses";
        }
    }
}
