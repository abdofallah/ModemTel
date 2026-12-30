using MTCore.Entities.Phone.Plan;
using MTCore.Entities.Phone.Usage;
using System.Globalization;

namespace MTInfrastructure.Plans
{
    public static class PlanImport
    {
        public const string BundleId = "minutes";

        public static PlanConfig FromUsageLimit(UsageLimitData limit, DateTime utcNow, TimeZoneInfo timeZone)
        {
            DateTime today = PlanCalendar.ToLocal(utcNow, timeZone).Date;
            bool countsOnlyIncoming = limit.CountInbound && !limit.CountOutbound;

            var cycle = new PlanCycle { Type = PlanCycleTypeEnum.None };
            if (limit.Period == UsagePeriodEnum.Monthly)
            {
                cycle = new PlanCycle { Type = PlanCycleTypeEnum.Monthly, MonthDay = Math.Clamp(limit.PeriodStartDay, 1, 28) };
            }
            else if (limit.Period != UsagePeriodEnum.Total)
            {
                bool isWeekly = limit.Period == UsagePeriodEnum.Weekly;
                int weekday = today.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)today.DayOfWeek;
                DateTime start = isWeekly ? today.AddDays(-((weekday - Math.Clamp(limit.PeriodStartDay, 1, 7) + 7) % 7)) : today;
                cycle = new PlanCycle { Type = PlanCycleTypeEnum.Days, Days = isWeekly ? 7 : 1, StartDate = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
            }

            return new PlanConfig
            {
                Name = "Usage limit",
                IsEnabled = limit.IsEnabled,
                Cycle = cycle,
                Bundles =
                {
                    new PlanBundle
                    {
                        Id = BundleId, Name = "Minutes", Kind = PlanBundleKindEnum.Minutes, Unit = PlanUnitEnum.Minutes, Amount = limit.LimitMinutes,
                        Destinations = PlanDestinationsEnum.Any, CountIncoming = limit.CountInbound, RoundingSeconds = limit.RoundUpToMinute ? 60 : 1
                    }
                },
                PayAsYouGo = new PlanPayAsYouGo { Mode = PayAsYouGoModeEnum.Off, Calls = !limit.BlockOutgoingAtLimit || countsOnlyIncoming, Sms = true, Data = true },
                WarningLevels = limit.WarningThresholds.ToList(),
                WebhookUrl = limit.WebhookUrl,
                NotifyEmails = limit.NotifyEmails.ToList()
            };
        }
    }
}
