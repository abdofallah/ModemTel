using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Helpers
{
    public class SmsFrame
    {
        private static readonly Regex SenderDetails = new Regex(@"^\+CMT:\s*""([^""]*)""(?:,(?:""[^""]*"")?,""[^""]*"",(\d+),)?");
        private static readonly Regex HeaderDetails = new Regex(@""",\d+,\d+,\d+,(\d+),""[^""]*"",\d+,(\d+)\s*$");
        private static readonly Regex PduHeader = new Regex(@"^\+CMT:\s*(?:""[^""]*"")?\s*,\s*(\d{1,3})\s*$");
        private static readonly Regex ModemLine = new Regex(@"^(\+[A-Z][A-Z0-9]*:|RING$|NO CARRIER$|VOICE CALL: )");
        private const int MaxNumberLength = 15;
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public string Body { get; }
        public string Rest { get; }
        public bool HasExactLength { get; }

        private SmsFrame(string body, string rest, bool hasExactLength = false)
        {
            Body = body;
            Rest = rest;
            HasExactLength = hasExactLength;
        }

        public static SmsFrame? ReadByLength(string header, string received)
        {
            var details = HeaderDetails.Match(header);
            if (!details.Success || !int.TryParse(details.Groups[2].Value, out int length) || length > 2000) return null;

            foreach (int size in new[] { length, length * 2, length * 4 })
            {
                if (received.Length < size + 2 || received[size] != '\r' || received[size + 1] != '\n') continue;

                string body = received.Substring(0, size);
                if (size == length || body.All(char.IsAsciiHexDigit)) return new SmsFrame(body, received.Substring(size + 2), true);
            }
            return null;
        }

        public static int? ReadPduLength(string header)
        {
            var match = PduHeader.Match(header);
            return match.Success ? int.Parse(match.Groups[1].Value) : null;
        }

        public static SmsFrame? ReadPdu(int length, string received)
        {
            int start = received.Length - received.TrimStart('\r', '\n').Length;
            if (received.Length < start + 2 || !byte.TryParse(received.AsSpan(start, 2), NumberStyles.AllowHexSpecifier, null, out byte centerLength)) return null;

            int size = 2 * (1 + centerLength + length);
            if (received.Length < start + size) return null;

            string body = received.Substring(start, size);
            string rest = received.Substring(start + size);
            if (rest.StartsWith("\r\n")) rest = rest.Substring(2);
            return body.All(char.IsAsciiHexDigit) ? new SmsFrame(body, rest, true) : null;
        }

        public static SmsFrame ReadToEnd(string received, bool isCommandPending, string? expectedEcho)
        {
            int modemLineStart = -1;
            int resultStart = -1;
            int echoStart = -1;
            int start = received.IndexOf('\n') + 1;
            while (start > 0 && start < received.Length)
            {
                int end = received.IndexOf('\n', start);
                string line = (end < 0 ? received.Substring(start) : received.Substring(start, end - start)).Trim();
                if (expectedEcho != null && line == expectedEcho) echoStart = start;
                if (modemLineStart < 0)
                {
                    if (ModemLine.IsMatch(line)) modemLineStart = start;
                    else if (line == "OK" || line == "ERROR") resultStart = start;
                }
                start = end + 1;
            }

            int split = modemLineStart >= 0 ? modemLineStart : isCommandPending ? resultStart : -1;
            if (echoStart >= 0 && (modemLineStart < 0 || echoStart < modemLineStart)) split = echoStart;
            return split < 0
                ? new SmsFrame(received, string.Empty)
                : new SmsFrame(received.Substring(0, split), received.Substring(split));
        }

        public static (string Sender, int? AddressType) ReadSender(string header)
        {
            var details = SenderDetails.Match(header);
            if (!details.Success || details.Groups[1].Value.Length == 0) return ("unknown", null);

            string sender = details.Groups[1].Value;
            if (!int.TryParse(details.Groups[2].Value, out int addressType)) return (sender.Length > MaxNumberLength ? DecodeName(sender) ?? sender : sender, null);

            bool isName = ((addressType >> 4) & 7) == 5;
            return (isName ? DecodeName(sender) ?? sender : sender, addressType);
        }

        private static string? DecodeName(string codes)
        {
            if (!codes.All(char.IsAsciiDigit)) return null;

            var name = new StringBuilder();
            int index = 0;
            while (index < codes.Length)
            {
                int size = codes[index] == '1' ? 3 : 2;
                if (index + size > codes.Length) return null;

                int code = int.Parse(codes.Substring(index, size));
                if (code < 32 || code > 126) return null;
                name.Append((char)code);
                index += size;
            }
            return name.ToString().Any(char.IsAsciiLetter) ? name.ToString().Trim() : null;
        }

        public string DecodeBody(string header)
        {
            string text = HasExactLength ? Body : Body.Trim('\r', '\n');
            var details = HeaderDetails.Match(header);
            if (details.Success && int.TryParse(details.Groups[1].Value, out int coding) && IsUcs2(coding)
                && Ucs2Hex.TryDecode(text, out var decoded))
            {
                text = decoded;
            }
            else
            {
                try { text = StrictUtf8.GetString(Encoding.Latin1.GetBytes(text)); }
                catch (DecoderFallbackException) { }
            }
            return text.Replace("\r\n", "\n");
        }

        private static bool IsUcs2(int coding)
        {
            return (coding < 128 && (coding & 0x0C) == 0x08) || (coding & 0xF0) == 0xE0;
        }
    }
}
