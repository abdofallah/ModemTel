using Microsoft.Extensions.Logging;
using MTCore.Entities.Phone.Call;
using MTCore.Entities.Phone.Message;
using MTCore.Entities.Phone.Plan;
using MTCore.Entities.Phone.Usage;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Live;
using MTInfrastructure.Plans;
using MTInfrastructure.Repositories.Phone;

namespace MTInfrastructure.Managers.Phone
{
    public class PlanUsageTracker
    {
        private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(2);

        private readonly PlanManager _planManager;
        private readonly CallManager _callManager;
        private readonly CallSessionRepository _callSessionRepository;
        private readonly MessageRepository _messageRepository;
        private readonly UsageLimitRepository _usageLimitRepository;
        private readonly LiveEventsManager _liveEventsManager;
        private readonly ILogger<PlanUsageTracker> _logger;
        private readonly Dictionary<string, DateTime> _nextChecks = new Dictionary<string, DateTime>();
        private readonly HashSet<string> _announcedEndings = new HashSet<string>();

        public PlanUsageTracker(
            PlanManager planManager,
            CallManager callManager,
            CallSessionRepository callSessionRepository,
            MessageRepository messageRepository,
            UsageLimitRepository usageLimitRepository,
            LiveEventsManager liveEventsManager,
            ILogger<PlanUsageTracker> logger)
        {
            _planManager = planManager;
            _callManager = callManager;
            _callSessionRepository = callSessionRepository;
            _messageRepository = messageRepository;
            _usageLimitRepository = usageLimitRepository;
            _liveEventsManager = liveEventsManager;
            _logger = logger;

            _callSessionRepository.OnChanged += callId => FinishEndedCall(callId).FireAndForget(_logger);
        }

        public async Task Start()
        {
            try
            {
                await MoveUsageLimits();
                await CleanUp(true);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error preparing the SIM plans");
            }
        }

        public async Task CheckRunningCalls()
        {
            var running = (await _callSessionRepository.GetActiveCallSessions()).Where(c => c.Status == CallStatusEnum.CallInProgress && c.AnsweredTime.HasValue).ToList();
            foreach (var id in _nextChecks.Keys.Where(id => running.All(c => c.Id != id)).ToList())
            {
                _nextChecks.Remove(id);
                _announcedEndings.Remove(id);
            }

            foreach (var call in running)
            {
                if (_nextChecks.TryGetValue(call.Id, out var next) && DateTime.UtcNow < next) continue;

                var check = await _planManager.CheckRunningCall(call.PhoneNumberId, call.Id, async () =>
                {
                    var current = await _callSessionRepository.GetCallSessionById(call.Id);
                    bool isIncoming = call.Direction == CallDirectionEnum.Inbound;
                    return (current?.Status == CallStatusEnum.CallInProgress, isIncoming, isIncoming ? call.From : call.To, call.AnsweredTime!.Value);
                });
                _nextChecks[call.Id] = check.NextCheckAt;
                if (check.Code == null || check.EndsAt == null)
                {
                    _announcedEndings.Remove(call.Id);
                    continue;
                }

                if (_announcedEndings.Add(call.Id))
                {
                    _liveEventsManager.Publish("plan.call_ending", new { phoneNumberId = call.PhoneNumberId, callId = call.Id, endsAt = check.EndsAt, code = check.Code });
                }
                if (DateTime.UtcNow >= check.EndsAt) await _callManager.EndCallByPlan(call.Id, check.Code);
            }
        }

        public async Task CleanUp(bool isStartup = false)
        {
            foreach (var plan in await _planManager.GetAllPlanData())
            {
                foreach (var use in plan.State.ActiveUses.Where(u => u.Service != PlanServiceEnum.Data))
                {
                    if (!isStartup && DateTime.UtcNow - use.StartedAt < StaleAfter) continue;

                    if (use.Service == PlanServiceEnum.Calls)
                    {
                        var call = await _callSessionRepository.GetCallSessionById(use.Id);
                        if (call != null && CallSessionRepository.ActiveStatuses.Contains(call.Status)) continue;
                        await _planManager.Finish(plan.PhoneNumberId, use.Id, GetSeconds(call) ?? (use.AnsweredAt == null ? null : PlanEngine.GetCovered(use)));
                    }
                    else
                    {
                        var message = await _messageRepository.GetMessageById(use.Id);
                        bool isPending = message?.Status is MessageStatusEnum.Queued or MessageStatusEnum.Sending;
                        if (isPending && !isStartup) continue;
                        bool isCounted = message?.Status is MessageStatusEnum.Sending or MessageStatusEnum.Sent or MessageStatusEnum.Delivered or MessageStatusEnum.NotConfirmed;
                        await _planManager.Finish(plan.PhoneNumberId, use.Id, isCounted ? PlanEngine.GetCovered(use) : null);
                    }
                }
            }
        }

        private async Task FinishEndedCall(string callId)
        {
            var call = await _callSessionRepository.GetCallSessionById(callId);
            if (call == null || CallSessionRepository.ActiveStatuses.Contains(call.Status)) return;
            await _planManager.Finish(call.PhoneNumberId, call.Id, GetSeconds(call));
        }

        private static long? GetSeconds(CallSessionData? call)
        {
            if (call?.AnsweredTime == null) return null;
            if (call.DurationSeconds != null) return Math.Max(1, call.DurationSeconds.Value);
            return call.EndTime == null ? null : (long)Math.Max(1, (call.EndTime.Value - call.AnsweredTime.Value).TotalSeconds);
        }

        private async Task MoveUsageLimits()
        {
            foreach (var limit in await _usageLimitRepository.GetUsageLimits())
            {
                if (limit.IsEnabled || limit.LimitMinutes > 0)
                {
                    var (start, _) = UsageCalculator.GetPeriod(limit, DateTime.UtcNow, TimeZoneInfo.Local);
                    var directions = new List<CallDirectionEnum>();
                    if (limit.CountInbound) directions.Add(CallDirectionEnum.Inbound);
                    if (limit.CountOutbound) directions.Add(CallDirectionEnum.Outbound);
                    var calls = await _callSessionRepository.GetAnsweredCallsSince(limit.PhoneNumberId, directions, start);
                    double usedMinutes = UsageCalculator.GetMinutes(calls.Select(c => c.DurationSeconds ?? 0), limit.RoundUpToMinute);

                    if (!await _planManager.ImportUsageLimit(limit, (long)Math.Ceiling(usedMinutes * 60))) continue;
                }
                await _usageLimitRepository.DeleteUsageLimit(limit.PhoneNumberId);
            }
        }
    }
}
