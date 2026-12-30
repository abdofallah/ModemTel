using MTCore.Entities.Modem;

namespace MTInfrastructure.Helpers
{
    public static class ModemInformationParser
    {
        public static ModemInformationData Parse(IEnumerable<string> lines)
        {
            var information = new ModemInformationData();
            var unlabeled = new List<string>();

            foreach (var rawLine in lines)
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("+") || line.Equals("OK", StringComparison.OrdinalIgnoreCase) || line.Equals("ATI", StringComparison.OrdinalIgnoreCase)) continue;

                int separator = line.IndexOf(':');
                if (separator < 0)
                {
                    unlabeled.Add(line);
                    continue;
                }

                string value = line.Substring(separator + 1).Trim();
                switch (line.Substring(0, separator).Trim().ToUpperInvariant())
                {
                    case "MANUFACTURER": information.Manufacturer = value; break;
                    case "MODEL": information.Model = value; break;
                    case "REVISION": information.Revision = value; break;
                    case "IMEI": information.IMEI = value; break;
                }
            }

            if (information.Manufacturer.Length == 0 && information.Model.Length == 0)
            {
                information.Manufacturer = unlabeled.ElementAtOrDefault(0) ?? string.Empty;
                information.Model = unlabeled.ElementAtOrDefault(1) ?? string.Empty;
            }

            return information;
        }
    }
}
