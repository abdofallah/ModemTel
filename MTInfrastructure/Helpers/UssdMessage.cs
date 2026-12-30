using System.Text.RegularExpressions;

namespace MTInfrastructure.Helpers
{
    public class UssdMessage
    {
        private const int MaxLength = 182;
        private static readonly Regex Format = new Regex(@"^\+CUSD:\s*(\d)(?:\s*,\s*""(.*?)(?:""(?:\s*,\s*(\d+))?\s*)?$)?", RegexOptions.Singleline);

        public int Status { get; private set; }
        public string Text { get; private set; } = string.Empty;
        public bool HasNetworkText { get; private set; }
        public bool IsReplyExpected => Status == 1;

        public static bool IsComplete(string received)
        {
            string value = received.Trim();
            int quotes = value.Count(c => c == '"');
            return quotes == 0
                || (quotes >= 2 && Regex.IsMatch(value, @"""\s*,\s*\d+$"))
                || (quotes % 2 == 0 && value.EndsWith('"'));
        }

        public static UssdMessage? Parse(string received)
        {
            var match = Format.Match(received.Trim());
            if (!match.Success) return null;

            var message = new UssdMessage { Status = int.Parse(match.Groups[1].Value) };
            string text = match.Groups[2].Value;
            if (match.Groups[3].Success && int.TryParse(match.Groups[3].Value, out int coding) && IsUcs2(coding) && Ucs2Hex.TryDecode(text, out var decoded))
            {
                text = coding == 0x11 ? decoded.Substring(1) : decoded;
            }

            text = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            message.HasNetworkText = text.Length > 0;
            message.Text = message.HasNetworkText ? text : Describe(message.Status);
            return message;
        }

        public static bool IsValidCode(string code)
        {
            return (code.StartsWith('*') || code.StartsWith('#')) && IsValidReply(code);
        }

        public static bool IsValidReply(string reply)
        {
            return reply.Length > 0 && reply.Length <= MaxLength && reply.All(c => c >= ' ' && c <= '~' && c != '"');
        }

        private static bool IsUcs2(int coding)
        {
            int group = coding >> 4;
            return coding == 0x11 || (((group >= 4 && group <= 7) || group == 9) && (coding & 0x0C) == 0x08);
        }

        private static string Describe(int status)
        {
            return status switch
            {
                1 => "The network is waiting for an answer.",
                2 => "The network ended the USSD session.",
                4 => "The network does not support this USSD request.",
                5 => "The network did not answer the USSD request in time.",
                _ => "The USSD request finished without a text."
            };
        }
    }
}
