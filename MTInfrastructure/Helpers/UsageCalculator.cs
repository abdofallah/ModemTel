using MTCore.Entities.Phone.Usage;

namespace MTInfrastructure.Helpers
{
    public static class UsageCalculator
    {
        public static (DateTime? Start, DateTime? End) GetPeriod(UsageLimitData limit, DateTime utcNow, TimeZoneInfo timeZone)
        {
            if (limit.Period == UsagePeriodEnum.Total)
            {
                return (limit.LastResetAt, null);
            }

            DateTime today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), timeZone).Date;
            DateTime localStart;
            DateTime localEnd;

            if (limit.Period == UsagePeriodEnum.Daily)
            {
                localStart = today;
                localEnd = today.AddDays(1);
            }
            else if (limit.Period == UsagePeriodEnum.Weekly)
            {
                int startDay = Math.Clamp(limit.PeriodStartDay, 1, 7);
                int currentDay = today.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)today.DayOfWeek;
                localStart = today.AddDays(-((currentDay - startDay + 7) % 7));
                localEnd = localStart.AddDays(7);
            }
            else
            {
                int startDay = Math.Clamp(limit.PeriodStartDay, 1, 28);
                localStart = new DateTime(today.Year, today.Month, startDay);
                if (today.Day < startDay) localStart = localStart.AddMonths(-1);
                localEnd = localStart.AddMonths(1);
            }

            DateTime start = ToUtc(localStart, timeZone);
            if (limit.LastResetAt.HasValue && limit.LastResetAt.Value > start)
            {
                start = limit.LastResetAt.Value;
            }

            return (start, ToUtc(localEnd, timeZone));
        }

        public static double GetMinutes(IEnumerable<int> callDurationsSeconds, bool roundUpToMinute)
        {
            double minutes = 0;
            foreach (var seconds in callDurationsSeconds)
            {
                if (seconds <= 0) continue;
                minutes += roundUpToMinute ? Math.Ceiling(seconds / 60.0) : seconds / 60.0;
            }
            return minutes;
        }

        public static double GetPercent(double usedMinutes, int limitMinutes)
        {
            return limitMinutes <= 0 ? 100 : usedMinutes * 100.0 / limitMinutes;
        }

        public static int GetPercentToNotify(UsageLimitData limit, double usedPercent, DateTime? periodStart)
        {
            int reached = usedPercent >= 100
                ? 100
                : limit.WarningThresholds.Where(t => t <= usedPercent).DefaultIfEmpty(0).Max();

            int alreadyNotified = limit.NotifiedPeriodStart == periodStart ? limit.NotifiedPercent : 0;
            return reached > alreadyNotified ? reached : 0;
        }

        private static DateTime ToUtc(DateTime local, TimeZoneInfo timeZone)
        {
            DateTime value = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            while (timeZone.IsInvalidTime(value)) value = value.AddMinutes(30);
            return TimeZoneInfo.ConvertTimeToUtc(value, timeZone);
        }
    }
}
