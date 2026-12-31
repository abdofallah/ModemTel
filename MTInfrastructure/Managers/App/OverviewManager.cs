using Microsoft.Extensions.Logging;
using MTCore.Entities.Helpers;
using MTCore.Entities.Modem;
using MTCore.Models.App;
using MTCore.Models.Modem;
using MTCore.Models.Phone.Call;
using MTCore.Models.Phone.Message;
using MTCore.Models.Phone.Plan;
using MTInfrastructure.Plans;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Modem;
using MTInfrastructure.Managers.Phone;
using MTInfrastructure.Managers.Recordings;

namespace MTInfrastructure.Managers.App
{
    public class OverviewManager
    {
        private readonly HistoryManager _historyManager;
        private readonly ModemManager _modemManager;
        private readonly PlanManager _planManager;
        private readonly RecordingManager _recordingManager;
        private readonly NotificationManager _notificationManager;
        private readonly ILogger<OverviewManager> _logger;

        public OverviewManager(HistoryManager historyManager, ModemManager modemManager, PlanManager planManager, RecordingManager recordingManager, NotificationManager notificationManager, ILogger<OverviewManager> logger)
        {
            _historyManager = historyManager;
            _modemManager = modemManager;
            _planManager = planManager;
            _recordingManager = recordingManager;
            _notificationManager = notificationManager;
            _logger = logger;
        }

        public async Task<FunctionReturnResult<OverviewModel>> GetOverview(string? from, string? to)
        {
            var result = new FunctionReturnResult<OverviewModel>();
            if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to) || !HistoryFilters.TryParseDates(from, to, out _, out _))
            {
                result.Code = "GetOverview:INVALID_DATES";
                result.Message = HistoryFilters.InvalidDatesMessage;
                return result;
            }

            try
            {
                var calls = await _historyManager.GetCallHistory(new CallHistoryRequestModel { From = from, To = to, PageSize = 1 });
                var messages = await _historyManager.GetMessageHistory(new MessageHistoryRequestModel { From = from, To = to, PageSize = 1 });
                var modems = await _modemManager.GetModemListAsModel();
                var plans = await _planManager.GetPlans();
                if (!calls.Success || !messages.Success || !modems.Success || !plans.Success)
                {
                    result.Code = "GetOverview:FAILED";
                    result.Message = "Could not read the overview";
                    return result;
                }

                result.Success = true;
                result.Data = new OverviewModel
                {
                    ActiveCalls = await _historyManager.GetActiveCalls(),
                    Calls = calls.Data!.Totals,
                    Messages = messages.Data!.Totals,
                    Recordings = await _recordingManager.GetUsage(),
                    Warnings = GetWarnings(modems.Data!, plans.Data!).Concat(await _recordingManager.GetWarnings()).Concat(await _notificationManager.GetOpenNotices()).ToList()
                };
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading overview");
                result.Code = "GetOverview:FAILED";
                result.Message = "Could not read the overview";
                return result;
            }
        }

        private static string DescribeWaiting(SmsStorageModel storage) => storage.WaitingCount == 0 ? string.Empty : $". {storage.WaitingCount} of them wait for a phone number";

        public static List<OverviewWarningModel> GetWarnings(List<ModemModel> modems, List<PlanItemModel> plans)
        {
            var warnings = new List<OverviewWarningModel>();

            foreach (var modem in modems)
            {
                if (modem.PortId == null)
                {
                    if (modem.AssignedPhoneNumberId != null) AddModemWarning(warnings, modem, "modem.disconnected", "critical", "is not connected");
                    continue;
                }

                if (modem.State == ModemStateEnum.Error)
                {
                    AddModemWarning(warnings, modem, "modem.error", "critical", "has an error");
                }
                else if (modem.SimState == ModemSimStateEnum.NotInserted)
                {
                    AddModemWarning(warnings, modem, "modem.sim", "critical", "has no SIM card");
                }
                else if (modem.SimState == ModemSimStateEnum.PinRequired || modem.SimState == ModemSimStateEnum.PukRequired)
                {
                    AddModemWarning(warnings, modem, "modem.sim", "critical", "has a locked SIM card");
                }
                else if (modem.SimState == ModemSimStateEnum.Error)
                {
                    AddModemWarning(warnings, modem, "modem.sim", "critical", "cannot read its SIM card");
                }

                if (modem.VoiceHelperState == VoiceHelperStateEnum.NotRunning) AddModemWarning(warnings, modem, "modem.voice_helper", "critical", "has no running voice helper, so calls may have no sound");
                else if (modem.VoiceHelperState is VoiceHelperStateEnum.Unknown or VoiceHelperStateEnum.AdbMissing) AddModemWarning(warnings, modem, "modem.voice_helper", "warning", "has a voice helper that cannot be checked");
                if (modem.IsSmsFormatRefused) AddModemWarning(warnings, modem, "modem.sms", "critical", "cannot send SMS, and long SMS arrive in pieces, because it refuses the SMS format that ModemTel needs");
                if (modem.SmsStorage?.Level == "Full") AddModemWarning(warnings, modem, "modem.sms_storage", "critical", $"has no free place for SMS, so new ones do not arrive{DescribeWaiting(modem.SmsStorage)}");
                else if (modem.SmsStorage?.Level == "NearlyFull") AddModemWarning(warnings, modem, "modem.sms_storage", "warning", $"has {modem.SmsStorage.Used} of {modem.SmsStorage.Total} places for SMS in use{DescribeWaiting(modem.SmsStorage)}");
                if (modem.IsNetworkRestorePending) AddModemWarning(warnings, modem, "modem.network_mode", "warning", "may still be on 2G after a balance check");
                if (modem.AssignedPhoneNumberId == null) AddModemWarning(warnings, modem, "modem.no_number", "warning", "has no phone number");
            }

            foreach (var item in plans.Where(p => p.State != null))
            {
                bool isStopped = item.State!.Status == PlanStatus.Stopped;
                if (isStopped || item.State.Status == PlanStatus.Low)
                {
                    warnings.Add(new OverviewWarningModel
                    {
                        Code = isStopped ? "plan.stopped" : "plan.low",
                        Severity = isStopped ? "critical" : "warning",
                        Message = $"{item.PhoneNumberName}: {item.State.Message}",
                        ModemIMEI = item.ModemIMEI,
                        PhoneNumberId = item.PhoneNumberId
                    });
                }
                if (item.State.Sync.Failures >= PlanEvents.FailuresBeforeEvent)
                {
                    warnings.Add(new OverviewWarningModel
                    {
                        Code = "plan.sync_failed",
                        Message = $"{item.PhoneNumberName}: the balance check keeps failing. {item.State.Sync.Message}",
                        ModemIMEI = item.ModemIMEI,
                        PhoneNumberId = item.PhoneNumberId
                    });
                }
            }

            return warnings;
        }

        private static void AddModemWarning(List<OverviewWarningModel> warnings, ModemModel modem, string code, string severity, string problem)
        {
            warnings.Add(new OverviewWarningModel
            {
                Code = code,
                Severity = severity,
                Message = $"{modem.FriendlyName} {problem}",
                ModemIMEI = modem.IMEI,
                PhoneNumberId = modem.AssignedPhoneNumberId
            });
        }
    }
}
