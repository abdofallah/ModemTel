using System.Globalization;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Helpers
{
    public static class HistoryFilters
    {
        public const int MaxPageSize = 100;
        public const string InvalidPagingMessage = "Page must start at 1 and page size must be from 1 to 100";
        public const string InvalidDatesMessage = "Enter valid dates, with the end after the start";
        private const int MaxPage = 1000000;
        private const int MaxSearchLength = 100;

        public static bool IsValidPaging(int page, int pageSize)
        {
            return page >= 1 && page <= MaxPage && pageSize >= 1 && pageSize <= MaxPageSize;
        }

        public static bool TryParseDates(string? from, string? to, out DateTime? fromUtc, out DateTime? toUtc)
        {
            toUtc = null;
            if (!TryParseDate(from, out fromUtc) || !TryParseDate(to, out toUtc)) return false;
            return fromUtc == null || toUtc == null || toUtc > fromUtc;
        }

        public static bool TryParseEnum<TEnum>(string? value, out TEnum? parsed) where TEnum : struct, Enum
        {
            parsed = null;
            if (string.IsNullOrWhiteSpace(value)) return true;
            if (!Enum.TryParse<TEnum>(value, true, out var result) || !Enum.IsDefined(result)) return false;

            parsed = result;
            return true;
        }

        public static bool TryParseEnums<TEnum>(string[]? values, out List<TEnum> parsed) where TEnum : struct, Enum
        {
            parsed = new List<TEnum>();
            foreach (var value in values ?? Array.Empty<string>())
            {
                if (!TryParseEnum<TEnum>(value, out var item)) return false;
                if (item.HasValue) parsed.Add(item.Value);
            }
            return true;
        }

        public static string? GetSearchPattern(string? search)
        {
            if (string.IsNullOrWhiteSpace(search)) return null;
            string text = search.Trim();
            return Regex.Escape(text.Length > MaxSearchLength ? text.Substring(0, MaxSearchLength) : text);
        }

        public static string CreateLogCursor(DateTime timestamp, string id)
        {
            return $"{new DateTimeOffset(DateTime.SpecifyKind(timestamp, DateTimeKind.Utc)).ToUnixTimeMilliseconds()}_{id}";
        }

        public static bool TryParseLogCursor(string? cursor, out DateTime? timestamp, out string? id)
        {
            timestamp = null;
            id = null;
            if (string.IsNullOrEmpty(cursor)) return true;

            int separator = cursor.IndexOf('_');
            if (separator <= 0 || separator == cursor.Length - 1) return false;
            if (!long.TryParse(cursor.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out long milliseconds)) return false;
            if (milliseconds > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()) return false;

            timestamp = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime;
            id = cursor.Substring(separator + 1);
            return true;
        }

        private static bool TryParseDate(string? value, out DateTime? utc)
        {
            utc = null;
            if (string.IsNullOrWhiteSpace(value)) return true;
            if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)) return false;

            utc = date.UtcDateTime;
            return true;
        }
    }
}
