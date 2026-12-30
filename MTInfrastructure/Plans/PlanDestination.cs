using MTCore.Entities.Phone.Plan;
using PhoneNumbers;

namespace MTInfrastructure.Plans
{
    public static class PlanDestination
    {
        public static string GetHomeCountry(string countryCode)
        {
            string value = countryCode.Trim().TrimStart('+').ToUpperInvariant();
            return int.TryParse(value, out int dialingCode) ? PhoneNumberUtil.GetInstance().GetRegionCodeForCountryCode(dialingCode) : value;
        }

        private static readonly string[] AlwaysEmergency = { "112", "911" };

        public static void Set(PlanUse use, string? number, string homeCountry)
        {
            use.Destination = number;
            string digits = string.Concat((number ?? string.Empty).Where(c => char.IsAsciiDigit(c) || c == '+' || c == '*' || c == '#'));
            string home = homeCountry.Trim().ToUpperInvariant();

            use.IsEmergency = !use.IsIncoming && IsEmergencyNumber(number, home);
            use.IsSpecialNumber = !use.IsIncoming && (use.IsEmergency || (!digits.StartsWith('+') && digits.Length <= 6) || digits.Any(c => c == '*' || c == '#'));
            use.Country = null;
            if (use.IsSpecialNumber) return;

            try
            {
                var util = PhoneNumberUtil.GetInstance();
                var parsed = util.Parse(digits, home);
                use.Country = util.GetRegionCodeForNumber(parsed);
                if (use.Country == null && util.GetCountryCodeForRegion(home) == parsed.CountryCode) use.Country = home;
                if (!use.IsIncoming && util.GetNumberType(parsed) == PhoneNumberType.PREMIUM_RATE) use.IsSpecialNumber = true;
            }
            catch (NumberParseException) { }
        }

        public static bool Matches(PlanDestinationsEnum destinations, List<string> countries, PlanUse use, string homeCountry)
        {
            return destinations switch
            {
                PlanDestinationsEnum.Any => true,
                PlanDestinationsEnum.Local => string.Equals(use.Country, homeCountry, StringComparison.OrdinalIgnoreCase),
                _ => use.Country != null && countries.Contains(use.Country, StringComparer.OrdinalIgnoreCase)
            };
        }

        public static bool IsEmergencyNumber(string? number, string homeCountry)
        {
            string digits = string.Concat((number ?? string.Empty).Where(c => char.IsAsciiDigit(c) || c == '+'));
            if (AlwaysEmergency.Contains(digits)) return true;
            try
            {
                return digits.Length > 0 && ShortNumberInfo.GetInstance().IsEmergencyNumber(digits, homeCountry.Trim().ToUpperInvariant());
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
