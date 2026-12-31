using System.Globalization;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Managers.Modem.Quectel
{
    public record QuectelKeyCallInfo(uint Serial, bool IsKnown, TimeSpan? Answered, TimeSpan? Ended);

    public record QuectelKeyInfo(uint Number, uint Serial, TimeSpan Age, char Digit)
    {
        public override string ToString()
        {
            return $"key press {Number}";
        }
    }

    public class QuectelKeyReply
    {
        public const string Version = "1.0.1";

        private static readonly Regex Head = new Regex(@"^keys version=(\S+) run=([0-9a-f]{16}) service=(\d) step=\d problem=\d code=-?\d{1,10} tries=\d{1,10} imei=(\d{14,16}|none) waited=(\d{1,9}) last=\d+ overflow=(\d{1,10}) others=\d+ other=-?\d+$");
        private static readonly Regex Call = new Regex(@"^call=(\d{1,10}) known=([01]) answered=(-1|\d{1,12}) ended=(-1|\d{1,12})$");
        private static readonly Regex Key = new Regex(@"^key=(\d{1,10}) call=(\d{1,10}) age=(\d{1,12}) digit=([0-9*#A-D])$");

        public string Run { get; private init; } = string.Empty;
        public bool IsRegistered { get; private init; } = false;
        public string? Imei { get; private init; } = null;
        public TimeSpan Waited { get; private init; } = TimeSpan.Zero;
        public uint Overflow { get; private init; } = 0;
        public List<QuectelKeyCallInfo> Calls { get; } = new List<QuectelKeyCallInfo>();
        public List<QuectelKeyInfo> Keys { get; } = new List<QuectelKeyInfo>();

        public static QuectelKeyReply? Parse(string output)
        {
            var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).SkipWhile(l => !l.StartsWith("keys version=")).ToList();
            int end = lines.IndexOf("end");
            if (end < 1) return null;

            var head = Head.Match(lines[0]);
            if (!head.Success || head.Groups[1].Value != Version || !TryReadNumber(head.Groups[6].Value, out uint overflow)) return null;

            var reply = new QuectelKeyReply
            {
                Run = head.Groups[2].Value,
                IsRegistered = head.Groups[3].Value == "1",
                Imei = head.Groups[4].Value == "none" ? null : head.Groups[4].Value,
                Waited = ReadTime(head.Groups[5].Value)!.Value,
                Overflow = overflow
            };
            foreach (string line in lines.Take(end).Skip(1))
            {
                var call = Call.Match(line);
                var key = Key.Match(line);
                if (call.Success && TryReadNumber(call.Groups[1].Value, out uint serial))
                {
                    reply.Calls.Add(new QuectelKeyCallInfo(serial, call.Groups[2].Value == "1", ReadTime(call.Groups[3].Value), ReadTime(call.Groups[4].Value)));
                }
                else if (key.Success && TryReadNumber(key.Groups[1].Value, out uint number) && TryReadNumber(key.Groups[2].Value, out uint owner))
                {
                    reply.Keys.Add(new QuectelKeyInfo(number, owner, ReadTime(key.Groups[3].Value)!.Value, key.Groups[4].Value[0]));
                }
                else return null;
            }
            return reply;
        }

        private static bool TryReadNumber(string text, out uint number)
        {
            return uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number);
        }

        private static TimeSpan? ReadTime(string text)
        {
            return text == "-1" ? null : TimeSpan.FromMilliseconds(long.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture));
        }
    }
}
