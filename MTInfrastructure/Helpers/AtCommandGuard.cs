using System.Text.RegularExpressions;

namespace MTInfrastructure.Helpers
{
    public static class AtCommandGuard
    {
        private const string UseCallButtons = "Use the call buttons or the calls API instead.";
        private const string UseMessages = "Use the messages API instead.";
        private const string ManagedByApp = "ModemTel manages this setting itself.";
        private const string BreaksConnection = "It would disconnect the modem from ModemTel.";

        private static readonly Dictionary<string, string> BlockedCommands = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "D", UseCallButtons },
            { "A", UseCallButtons },
            { "H", UseCallButtons },
            { "O", UseCallButtons },
            { "S0", UseCallButtons },
            { "+CHUP", UseCallButtons },
            { "+QHUP", UseCallButtons },
            { "+CHLD", UseCallButtons },
            { "+CVHU", UseCallButtons },
            { "+VTS", UseCallButtons },
            { "+CUSD", "Send it with the USSD command type instead." },
            { "+CMGS", UseMessages },
            { "+CMSS", UseMessages },
            { "+CMGW", UseMessages },
            { "+CMGC", UseMessages },
            { "+CMGL", UseMessages },
            { "+CMGD", UseMessages },
            { "+CMGF", ManagedByApp },
            { "+CSCS", ManagedByApp },
            { "+CSDH", ManagedByApp },
            { "+CMGR", UseMessages },
            { "+CPMS", ManagedByApp },
            { "+CNMI", ManagedByApp },
            { "+CLIP", ManagedByApp },
            { "+COLP", ManagedByApp },
            { "+CRC", ManagedByApp },
            { "+MORING", ManagedByApp },
            { "+CLVL", ManagedByApp },
            { "+CPCMREG", ManagedByApp },
            { "+CPCMFRM", ManagedByApp },
            { "+QPCMV", ManagedByApp },
            { "E", ManagedByApp },
            { "Q", ManagedByApp },
            { "V", ManagedByApp },
            { "Z", ManagedByApp },
            { "&F", ManagedByApp },
            { "+IPR", BreaksConnection },
            { "+CFUN", BreaksConnection },
            { "+CRESET", BreaksConnection },
            { "+CPOF", BreaksConnection },
            { "+QPOWD", BreaksConnection }
        };

        public static bool ChangesBalanceCheck(string commandLine)
        {
            return Regex.IsMatch(RemoveWhitespace(commandLine), @"\+(CUSD|CNMP|CMNB|QCFG|COPS=|CGATT=)", RegexOptions.IgnoreCase);
        }

        public static string? GetBlockedReason(string commandLine)
        {
            string line = commandLine.Trim();
            if (line.Any(char.IsControl))
            {
                return "Send one command at a time, without line breaks or control characters.";
            }

            if (line.StartsWith("A/", StringComparison.OrdinalIgnoreCase))
            {
                return "Command 'A/' is not allowed here because it repeats the previous command.";
            }

            if (!line.StartsWith("AT", StringComparison.OrdinalIgnoreCase))
            {
                return "The command must start with AT.";
            }

            foreach (var name in GetCommandNames(line.Substring(2)))
            {
                if (BlockedCommands.TryGetValue(name, out var reason))
                {
                    return $"Command 'AT{name.ToUpperInvariant()}' is not allowed here. {reason}";
                }
            }

            return null;
        }

        private static IEnumerable<string> GetCommandNames(string body)
        {
            int index = 0;
            while (index < body.Length)
            {
                char current = body[index];
                if (current == ';' || char.IsWhiteSpace(current))
                {
                    index++;
                    continue;
                }

                if (!char.IsLetter(current) && current != '&' && current != '\\')
                {
                    int nameEnd = index + 1;
                    while (nameEnd < body.Length && !"=?;".Contains(body[nameEnd])) nameEnd++;
                    yield return RemoveWhitespace(body.Substring(index, nameEnd - index));
                    index = SkipToSeparator(body, nameEnd);
                    continue;
                }

                string name = current.ToString();
                index++;
                if (current == '&' || current == '\\')
                {
                    while (index < body.Length && char.IsWhiteSpace(body[index])) index++;
                    if (index < body.Length) name += body[index++];
                }

                int digitsStart = index;
                while (index < body.Length && (char.IsDigit(body[index]) || char.IsWhiteSpace(body[index]))) index++;

                if (char.ToUpperInvariant(current) == 'S')
                {
                    string register = RemoveWhitespace(body.Substring(digitsStart, index - digitsStart)).TrimStart('0');
                    name += register.Length == 0 ? "0" : register;
                    if (index < body.Length && body[index] == '?')
                    {
                        index++;
                        continue;
                    }
                    if (index < body.Length && body[index] == '=')
                    {
                        index++;
                        while (index < body.Length && (char.IsDigit(body[index]) || char.IsWhiteSpace(body[index]))) index++;
                    }
                }

                yield return name;

                if (char.ToUpperInvariant(current) == 'D')
                {
                    index = SkipToSeparator(body, index);
                }
            }
        }

        private static int SkipToSeparator(string body, int index)
        {
            bool quoted = false;
            while (index < body.Length)
            {
                if (body[index] == '"') quoted = !quoted;
                else if (body[index] == ';' && !quoted) break;
                index++;
            }
            return index;
        }

        private static string RemoveWhitespace(string value)
        {
            return string.Concat(value.Where(c => !char.IsWhiteSpace(c)));
        }
    }
}
