using MTCore.Entities.Modem;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Helpers
{
    public static class SimCardReply
    {
        private static readonly Regex CardId = new Regex(@"^(?:\+(?:C?ICCID|QCCID|CCID):\s*)?""?([0-9A-F]{18,20})""?$", RegexOptions.IgnoreCase);
        private static readonly Regex CardFile = new Regex(@"^\+CRSM:\s*144\s*,\s*\d+\s*,\s*""?([0-9A-F]{20})""?$", RegexOptions.IgnoreCase);

        public static ModemSimStateEnum ReadState(IEnumerable<string> lines)
        {
            string text = string.Join("\n", lines).ToUpperInvariant();
            bool HasError(int code) => Regex.IsMatch(text, $@"\+CME ERROR:\s*{code}\b");

            if (text.Contains("+CPIN: READY")) return ModemSimStateEnum.Ready;
            if (text.Contains("SIM PIN") || HasError(11)) return ModemSimStateEnum.PinRequired;
            if (text.Contains("SIM PUK") || HasError(12)) return ModemSimStateEnum.PukRequired;
            if (text.Contains("NOT INSERTED") || text.Contains("REMOVED") || HasError(10)) return ModemSimStateEnum.NotInserted;
            if (text.Contains("NOT READY") || text.Contains("SIM BUSY") || HasError(14)) return ModemSimStateEnum.Initializing;
            return ModemSimStateEnum.Unknown;
        }

        public static string? ReadCardId(IEnumerable<string> lines)
        {
            foreach (string line in lines)
            {
                var id = CardId.Match(line.Trim());
                if (id.Success) return Clean(id.Groups[1].Value);

                var file = CardFile.Match(line.Trim());
                if (file.Success) return Clean(string.Concat(file.Groups[1].Value.Chunk(2).Select(pair => $"{pair[1]}{pair[0]}")));
            }
            return null;
        }

        private static string? Clean(string id)
        {
            id = id.ToUpperInvariant().TrimEnd('F');
            return id.Length >= 18 ? id : null;
        }
    }
}