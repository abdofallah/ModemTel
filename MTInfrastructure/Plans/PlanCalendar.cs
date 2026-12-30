using MTCore.Entities.Phone.Plan;
using System.Globalization;

namespace MTInfrastructure.Plans
{
    public static class PlanCalendar
    {
        public static TimeZoneInfo GetTimeZone(PlanConfig config)
        {
            return !string.IsNullOrWhiteSpace(config.TimeZone) && TimeZoneInfo.TryFindSystemTimeZoneById(config.TimeZone, out var zone)
                ? zone
                : TimeZoneInfo.Local;
        }

        public static bool TryParseStart(PlanCycle cycle, out DateTime start)
        {
            string time = string.IsNullOrWhiteSpace(cycle.StartTime) ? "00:00" : cycle.StartTime.Trim();
            return DateTime.TryParseExact($"{cycle.StartDate?.Trim()} {time}", "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out start);
        }

        public static (DateTime Start, DateTime? End) GetCurrent(PlanConfig config, DateTime utcNow)
        {
            var zone = GetTimeZone(config);
            DateTime now = ToLocal(utcNow, zone);

            if (config.Cycle.Type == PlanCycleTypeEnum.Monthly)
            {
                DateTime start = MonthDate(now.Year, now.Month, config.Cycle.MonthDay);
                if (start > now)
                {
                    DateTime previous = new DateTime(now.Year, now.Month, 1).AddMonths(-1);
                    start = MonthDate(previous.Year, previous.Month, config.Cycle.MonthDay);
                }
                return (ToUtc(start, zone), GetEnd(config, ToUtc(start, zone)));
            }

            if (config.Cycle.Type == PlanCycleTypeEnum.Days)
            {
                if (!TryParseStart(config.Cycle, out var start)) start = now.Date;
                if (config.Cycle.RenewsAutomatically)
                {
                    start = start.AddDays(Math.Floor((now - start).TotalDays / config.Cycle.Days) * config.Cycle.Days);
                }
                return (ToUtc(start, zone), GetEnd(config, ToUtc(start, zone)));
            }

            return (utcNow, null);
        }

        public static DateTime? GetEnd(PlanConfig config, DateTime utcStart)
        {
            var zone = GetTimeZone(config);
            DateTime start = ToLocal(utcStart, zone);

            if (config.Cycle.Type == PlanCycleTypeEnum.Days) return ToUtc(start.AddDays(config.Cycle.Days), zone);
            if (config.Cycle.Type == PlanCycleTypeEnum.None) return null;

            DateTime sameMonth = MonthDate(start.Year, start.Month, config.Cycle.MonthDay);
            if (sameMonth > start) return ToUtc(sameMonth, zone);

            DateTime next = new DateTime(start.Year, start.Month, 1).AddMonths(1);
            DateTime end = MonthDate(next.Year, next.Month, config.Cycle.MonthDay);
            if ((end - start).TotalDays < 1)
            {
                next = next.AddMonths(1);
                end = MonthDate(next.Year, next.Month, config.Cycle.MonthDay);
            }
            return ToUtc(end, zone);
        }

        public static DateTime ToLocal(DateTime utc, TimeZoneInfo zone)
        {
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);
        }

        public static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
        {
            DateTime value = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            while (zone.IsInvalidTime(value)) value = value.AddMinutes(30);
            return TimeZoneInfo.ConvertTimeToUtc(value, zone);
        }

        private static DateTime MonthDate(int year, int month, int day)
        {
            return new DateTime(year, month, Math.Min(Math.Max(day, 1), DateTime.DaysInMonth(year, month)));
        }
    }
}
