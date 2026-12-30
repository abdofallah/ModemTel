using PhoneNumbers;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Helpers
{
    public static class PhoneNumberFormatter
    {
        public static string ToE164(string countryCode, string number)
        {
            return TryFormat(countryCode, number) ?? number.Trim();
        }

        public static string NormalizeStored(string value)
        {
            var match = Regex.Match(value, @"^\+?([A-Z]{2})(\d{4,})$");
            return match.Success ? TryFormat(match.Groups[1].Value, match.Groups[2].Value) ?? value : value;
        }

        private static string? TryFormat(string countryCode, string number)
        {
            string country = countryCode.Trim().TrimStart('+');
            string input = number.Trim();
            bool isDialingCode = country.Length > 0 && country.All(char.IsAsciiDigit);
            if (isDialingCode && !input.StartsWith("+")) input = $"+{country}{input}";

            try
            {
                var numberUtil = PhoneNumberUtil.GetInstance();
                var parsed = numberUtil.Parse(input, isDialingCode ? null : country.ToUpperInvariant());
                return numberUtil.Format(parsed, PhoneNumberFormat.E164);
            }
            catch (NumberParseException)
            {
                return null;
            }
        }
    }
}
