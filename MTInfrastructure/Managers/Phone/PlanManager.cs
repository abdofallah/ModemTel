using Microsoft.Extensions.Logging;
using MTCore.Entities.Helpers;
using MTCore.Entities.Phone.Plan;
using MTCore.Entities.Phone.Usage;
using MTCore.Interfaces.Proxy;
using MTCore.Models.Phone.Plan;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Live;
using MTInfrastructure.Plans;
using System.Collections.Concurrent;

namespace MTInfrastructure.Managers.Phone
{
    public record PlanNumber(string Id, string Name, string HomeCountry, string? ModemIMEI);

    public interface IPlanNumbers
    {
        Task<PlanNumber?> GetNumber(string phoneNumberId);
        Task<List<PlanNumber>> GetNumbers();
    }

    public interface IPlanStore
    {
        Task<List<PlanData>> GetPlans();
        Task<PlanData?> GetPlan(string phoneNumberId);
        Task SavePlan(PlanData plan);
        Task<bool> DeletePlan(string phoneNumberId);
        Task AddEntries(List<PlanLedgerEntry> entries);
        Task<bool> HasEntry(string entryId);
        Task<(List<PlanLedgerEntry> items, long total)> GetEntries(string phoneNumberId, List<PlanEntryTypeEnum> types, DateTime? from, DateTime? to, int page, int pageSize);
    }

    public interface IPlanNotifier
    {
        Task NotifyPlan(PlanNumber number, PlanData plan, PlanEvent planEvent);
    }

    public class PlanCallCheck
    {
        public DateTime? EndsAt { get; set; } = null;
        public string? Code { get; set; } = null;
        public DateTime NextCheckAt { get; set; }
    }

    public class PlanManager : IDataUsagePlan
    {
        public const int MinCallSeconds = 10;
        public const int LookAheadSeconds = 20;
        private const int ReserveSeconds = 30;
        private const int RecheckSeconds = 15;
        public const int HangUpMarginSeconds = 4;

        private readonly IPlanStore _store;
        private readonly IPlanNumbers _numbers;
        private readonly IPlanNotifier _notifier;
        private readonly LiveEventsManager _liveEventsManager;
        private readonly ILogger<PlanManager> _logger;
        private readonly Func<DateTime> _clock;
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new ConcurrentDictionary<string, SemaphoreSlim>();

        public PlanManager(IPlanStore store, IPlanNumbers numbers, IPlanNotifier notifier, LiveEventsManager liveEventsManager, ILogger<PlanManager> logger, Func<DateTime>? clock = null)
        {
            _store = store;
            _numbers = numbers;
            _notifier = notifier;
            _liveEventsManager = liveEventsManager;
            _logger = logger;
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        public Func<string, bool> IsCheckRunning { get; set; } = _ => false;

        public async Task<FunctionReturnResult<List<PlanItemModel>>> GetPlans()
        {
            var plans = (await _store.GetPlans()).ToDictionary(p => p.PhoneNumberId);
            var numbers = await _numbers.GetNumbers();
            return new FunctionReturnResult<List<PlanItemModel>>
            {
                Success = true,
                Data = numbers.Select(n => ToItem(n, plans.GetValueOrDefault(n.Id))).ToList()
            };
        }

        public async Task<FunctionReturnResult<PlanItemModel>> GetPlan(string phoneNumberId)
        {
            var number = await _numbers.GetNumber(phoneNumberId);
            if (number == null) return Fail<PlanItemModel>("GetPlan:NOT_FOUND", "Phone number not found");
            return new FunctionReturnResult<PlanItemModel> { Success = true, Data = ToItem(number, await _store.GetPlan(phoneNumberId)) };
        }

        public Task<PlanData?> GetPlanData(string phoneNumberId)
        {
            return _store.GetPlan(phoneNumberId);
        }

        public Task<List<PlanData>> GetAllPlanData()
        {
            return _store.GetPlans();
        }

        public async Task<FunctionReturnResult<PlanItemModel>> SavePlan(string phoneNumberId, PlanConfig config)
        {
            var number = await _numbers.GetNumber(phoneNumberId);
            if (number == null) return Fail<PlanItemModel>("SavePlan:NOT_FOUND", "Phone number not found");

            var problem = PlanValidator.Validate(config);
            if (problem != null) return Fail<PlanItemModel>($"SavePlan:{problem.Value.Code}", problem.Value.Message);

            try
            {
                await Change(phoneNumberId, change =>
                {
                    PlanEngine.ChangeConfig(change.Plan, config, change.Now);
                    change.IsChanged = true;
                    return Task.CompletedTask;
                }, () => PlanEngine.Create(phoneNumberId, number.HomeCountry, config, _clock()));
                return await GetPlan(phoneNumberId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving plan");
                return Fail<PlanItemModel>("SavePlan:FAILED", "Could not save the plan");
            }
        }

        public async Task<FunctionReturnResult> DeletePlan(string phoneNumberId)
        {
            var planLock = GetLock(phoneNumberId);
            await planLock.WaitAsync();
            try
            {
                if (!await _store.DeletePlan(phoneNumberId)) return new FunctionReturnResult { Code = "DeletePlan:NOT_FOUND", Message = "This phone number has no plan" };
            }
            finally
            {
                planLock.Release();
            }

            var number = await _numbers.GetNumber(phoneNumberId);
            if (number != null) _liveEventsManager.Publish("plan.updated", ToItem(number, null));
            return new FunctionReturnResult { Success = true };
        }

        public async Task<FunctionReturnResult<PlanItemModel>> CorrectPlan(string phoneNumberId, PlanCorrectionModel model)
        {
            string? problem = null;
            try
            {
                bool exists = await Change(phoneNumberId, change =>
                {
                    var values = new PlanValues { Credit = model.Credit };
                    if (model.Credit < 0 || model.Credit > 1000000) problem = "The credit must be from 0 to 1000000";
                    foreach (var item in model.Bundles ?? new List<PlanBundleCorrectionModel>())
                    {
                        var bundle = change.Plan.Config.Bundles.FirstOrDefault(b => b.Id == item.BundleId);
                        bool isUnitValid = bundle?.Kind switch
                        {
                            PlanBundleKindEnum.Minutes => item.Unit == PlanUnitEnum.Minutes,
                            PlanBundleKindEnum.Sms => item.Unit == PlanUnitEnum.Messages,
                            PlanBundleKindEnum.Data => item.Unit is PlanUnitEnum.MB or PlanUnitEnum.GB,
                            _ => false
                        };
                        if (bundle == null || bundle.IsUnlimited || !isUnitValid) problem = "One of the bundles or its unit is not valid";
                        else if (item.Remaining < 0 || item.Remaining > 1000000) problem = $"{bundle.Name}: enter what is left, from 0 to 1000000";
                        else values.Remaining[bundle.Id] = PlanEngine.ToBaseUnits(item.Remaining, item.Unit, change.Plan.Config.DataUnitBase);
                    }
                    if (problem == null && values.Remaining.Count == 0 && values.Credit == null) problem = "Enter at least one value";
                    if (problem != null) return Task.CompletedTask;

                    string? note = string.IsNullOrWhiteSpace(model.Note) ? null : model.Note.Trim();
                    PlanEngine.Correct(change.Plan, values, null, PlanEntryTypeEnum.ManualCorrection, note?.Length > 500 ? note.Substring(0, 500) : note, change.Now);
                    change.IsChanged = true;
                    return Task.CompletedTask;
                });
                if (!exists) return Fail<PlanItemModel>("CorrectPlan:NOT_FOUND", "This phone number has no plan");
                return problem == null ? await GetPlan(phoneNumberId) : Fail<PlanItemModel>("CorrectPlan:INVALID", problem);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error correcting plan");
                return Fail<PlanItemModel>("CorrectPlan:FAILED", "Could not save the values");
            }
        }

        public async Task<FunctionReturnResult<PlanHistoryModel>> GetHistory(string phoneNumberId, PlanHistoryRequestModel request)
        {
            if (!HistoryFilters.IsValidPaging(request.Page, request.PageSize)) return Fail<PlanHistoryModel>("GetPlanHistory:INVALID_PAGING", HistoryFilters.InvalidPagingMessage);
            if (!HistoryFilters.TryParseDates(request.From, request.To, out var from, out var to)) return Fail<PlanHistoryModel>("GetPlanHistory:INVALID_DATES", HistoryFilters.InvalidDatesMessage);
            if (!HistoryFilters.TryParseEnums<PlanEntryTypeEnum>(request.Type, out var types)) return Fail<PlanHistoryModel>("GetPlanHistory:INVALID_TYPE", "Unknown type");

            try
            {
                var (items, total) = await _store.GetEntries(phoneNumberId, types, from, to, request.Page, request.PageSize);
                return new FunctionReturnResult<PlanHistoryModel>
                {
                    Success = true,
                    Data = new PlanHistoryModel
                    {
                        Total = total,
                        Page = request.Page,
                        PageSize = request.PageSize,
                        Items = items.Select(e => new PlanHistoryItemModel
                        {
                            Id = e.Id,
                            Type = e.Type.ToString(),
                            At = e.At,
                            Note = e.Note,
                            ReferenceId = e.ReferenceId,
                            Destination = e.Destination,
                            Amount = e.Amount,
                            Unit = e.Unit,
                            Charges = e.Charges,
                            Balances = e.Balances,
                            Cost = e.Cost,
                            CreditBefore = e.CreditBefore,
                            CreditAfter = e.CreditAfter
                        }).ToList()
                    }
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading plan history");
                return Fail<PlanHistoryModel>("GetPlanHistory:FAILED", "Could not read the history");
            }
        }

        public Task<FunctionReturnResult> AllowCall(string phoneNumberId, string callId, string remoteNumber, bool isIncoming)
        {
            return Allow(phoneNumberId, PlanServiceEnum.Calls, callId, remoteNumber, isIncoming, MinCallSeconds);
        }

        public Task<FunctionReturnResult> AllowSms(string phoneNumberId, string messageId, string destination, int parts)
        {
            return Allow(phoneNumberId, PlanServiceEnum.Sms, messageId, destination, false, parts);
        }

        public async Task<FunctionReturnResult> CheckData(string phoneNumberId)
        {
            var plan = await _store.GetPlan(phoneNumberId);
            if (plan == null || !plan.Config.IsEnabled) return new FunctionReturnResult { Success = true };

            PlanEngine.Advance(plan, _clock());
            string? code = PlanEngine.Probe(plan, new PlanUse { Service = PlanServiceEnum.Data }, _clock());
            return code == null
                ? new FunctionReturnResult { Success = true }
                : new FunctionReturnResult { Code = code, Message = PlanView.GetRefusal(code) };
        }

        public Task<FunctionReturnResult> ReserveData(string phoneNumberId, string useId, long totalBytes)
        {
            return Allow(phoneNumberId, PlanServiceEnum.Data, useId, null, false, totalBytes);
        }

        public async Task<FunctionReturnResult> CommitData(string phoneNumberId, string useId, long actualBytes)
        {
            try
            {
                await Change(phoneNumberId, async change =>
                {
                    bool isActive = change.Plan.State.ActiveUses.Any(u => u.Id == useId);
                    if (actualBytes <= 0)
                    {
                        PlanEngine.Release(change.Plan, useId);
                        change.IsChanged = isActive;
                        return;
                    }

                    string entryId = PlanEngine.GetEntryId(phoneNumberId, PlanServiceEnum.Data, useId);
                    if (!isActive)
                    {
                        if (change.Plan.PendingEntries.Any(e => e.Id == entryId) || await _store.HasEntry(entryId)) return;
                        PlanEngine.Reserve(change.Plan, NewUse(change.Plan, PlanServiceEnum.Data, useId, null, false, change.Now), actualBytes, change.Now, true);
                    }
                    PlanEngine.Commit(change.Plan, useId, actualBytes, change.Now);
                    change.IsChanged = true;
                });
                return new FunctionReturnResult { Success = true };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error counting data");
                return new FunctionReturnResult { Code = "CommitData:FAILED", Message = "Could not store the used data" };
            }
        }

        public async Task<DateTime?> GetDataCycleStart(string phoneNumberId)
        {
            var plan = await _store.GetPlan(phoneNumberId);
            if (plan == null || plan.Config.Cycle.Type == PlanCycleTypeEnum.None) return null;

            PlanEngine.Advance(plan, _clock());
            return plan.State.CycleStart;
        }

        public async Task<FunctionReturnResult<PlanItemModel>> ConfirmRenewal(string phoneNumberId)
        {
            try
            {
                bool isConfirmed = false;
                bool exists = await Change(phoneNumberId, change =>
                {
                    isConfirmed = PlanEngine.ConfirmRenewal(change.Plan, change.Now);
                    change.IsChanged = isConfirmed;
                    return Task.CompletedTask;
                });
                if (!exists) return Fail<PlanItemModel>("ConfirmPlanRenewal:NOT_FOUND", "This phone number has no plan");
                return isConfirmed ? await GetPlan(phoneNumberId) : Fail<PlanItemModel>("ConfirmPlanRenewal:NOT_NEEDED", "The renewal does not need to be confirmed");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error confirming a plan renewal");
                return Fail<PlanItemModel>("ConfirmPlanRenewal:FAILED", "Could not confirm the renewal");
            }
        }

        public async Task<bool> ImportUsageLimit(UsageLimitData limit, long usedSeconds)
        {
            var number = await _numbers.GetNumber(limit.PhoneNumberId);
            if (number == null || await _store.GetPlan(limit.PhoneNumberId) != null) return true;

            var config = PlanImport.FromUsageLimit(limit, _clock(), TimeZoneInfo.Local);
            var problem = PlanValidator.Validate(config);
            if (problem != null)
            {
                _logger.LogWarning($"The usage limit of phone number {limit.PhoneNumberId} could not become a plan: {problem.Value.Message}");
                return false;
            }

            await Change(limit.PhoneNumberId, _ => Task.CompletedTask, () =>
            {
                var plan = PlanEngine.Create(limit.PhoneNumberId, number.HomeCountry, config, _clock());
                long left = Math.Max(0, limit.LimitMinutes * 60L - usedSeconds);
                PlanEngine.Correct(plan, new PlanValues { Remaining = { [PlanImport.BundleId] = left } }, null, PlanEntryTypeEnum.ManualCorrection, "Moved from the usage limit", _clock());
                return plan;
            });
            return true;
        }

        public Task Finish(string phoneNumberId, string useId, long? amount)
        {
            return Change(phoneNumberId, change =>
            {
                if (change.Plan.State.ActiveUses.All(u => u.Id != useId)) return Task.CompletedTask;
                if (amount == null) PlanEngine.Release(change.Plan, useId);
                else PlanEngine.Commit(change.Plan, useId, amount.Value, change.Now);
                change.IsChanged = true;
                return Task.CompletedTask;
            });
        }

        public async Task<PlanCallCheck> CheckRunningCall(string phoneNumberId, string callId, Func<Task<(bool isRunning, bool isIncoming, string remoteNumber, DateTime answeredAt)>> loadCall)
        {
            var check = new PlanCallCheck { NextCheckAt = _clock().AddSeconds(RecheckSeconds) };
            await Change(phoneNumberId, async change =>
            {
                var call = await loadCall();
                if (!call.isRunning) return;

                var use = change.Plan.State.ActiveUses.FirstOrDefault(u => u.Id == callId);
                if (use == null)
                {
                    use = NewUse(change.Plan, PlanServiceEnum.Calls, callId, call.remoteNumber, call.isIncoming, change.Now);
                    PlanEngine.Reserve(change.Plan, use, 1, change.Now, true);
                    change.IsChanged = true;
                }
                if (use.AnsweredAt == null)
                {
                    use.AnsweredAt = call.answeredAt;
                    change.IsChanged = true;
                }

                long covered = PlanEngine.GetCovered(use);
                long needed = (long)Math.Max(0, (change.Now - use.AnsweredAt.Value).TotalSeconds) + LookAheadSeconds;
                if (covered >= needed)
                {
                    check.NextCheckAt = GetNextCheck(use, change.Now);
                    return;
                }

                check.Code = PlanEngine.Reserve(change.Plan, use, Math.Max(needed, covered + ReserveSeconds), change.Now);
                long nowCovered = PlanEngine.GetCovered(use);
                if (nowCovered != covered) change.IsChanged = true;
                check.NextCheckAt = GetNextCheck(use, change.Now);
                if (check.Code != null) check.NextCheckAt = check.EndsAt ??= use.AnsweredAt.Value.AddSeconds(nowCovered - HangUpMarginSeconds);
            });
            return check;
        }

        private static DateTime GetNextCheck(PlanUse use, DateTime now)
        {
            DateTime answeredAt = use.AnsweredAt!.Value;
            DateTime next = answeredAt.AddSeconds(PlanEngine.GetCovered(use) - LookAheadSeconds + 1);
            long end = 0;
            foreach (var segment in use.Segments)
            {
                end += segment.Block * segment.Count;
                DateTime segmentEnd = answeredAt.AddSeconds(end);
                if (segmentEnd > now && segmentEnd < next) return segmentEnd;
            }
            return next;
        }

        public async Task<PlanRefusalModel?> GetRefusalDetails(string? phoneNumberId, PlanServiceEnum service, string? destination)
        {
            var plan = phoneNumberId == null ? null : await _store.GetPlan(phoneNumberId);
            if (plan == null) return null;

            DateTime now = _clock();
            PlanEngine.Advance(plan, now);
            var balances = PlanEngine.GetCoveringBundles(plan, NewUse(plan, service, string.Empty, destination, false, now))
                .Select(b => PlanEngine.GetBalance(plan, b.Id))
                .Where(b => !PlanEngine.IsBundleExpired(plan, b, now))
                .ToList();
            return new PlanRefusalModel
            {
                PhoneNumberId = plan.PhoneNumberId,
                Remaining = balances.Any(b => PlanEngine.GetRemaining(b) == null) ? null : balances.Sum(b => PlanEngine.GetAvailable(plan, b)),
                Unit = PlanEngine.GetUnit(service),
                Credit = plan.State.Credit,
                RenewsAt = plan.Config.Cycle.RenewsAutomatically ? plan.State.CycleEnd : null
            };
        }

        public async Task<bool> ApplySync(string phoneNumberId, PlanValues values, PlanSnapshot snapshot, DateTime startedAt, bool isTest, bool isPartial = false)
        {
            bool isApplied = false;
            await Change(phoneNumberId, change =>
            {
                bool isValid = isTest
                    ? values.Remaining.Keys.Concat(values.BundleExpiry.Keys).All(id => change.Plan.Config.Bundles.Any(b => b.Id == id && !b.IsUnlimited))
                        && (change.Plan.Config.Cycle.Type == PlanCycleTypeEnum.None || change.Plan.State.CycleStart <= startedAt)
                    : PlanEngine.IsSnapshotValid(change.Plan, snapshot);
                if (!isValid) return Task.CompletedTask;

                bool wasSynced = change.Plan.State.Sync.LastSuccessAt != null;
                PlanEngine.Correct(change.Plan, values, snapshot, PlanEntryTypeEnum.SyncCorrection, null, change.Now);
                if (wasSynced)
                {
                    foreach (var bundle in change.Plan.Config.Bundles.Where(b => values.Remaining.ContainsKey(b.Id)))
                    {
                        var difference = PlanEvents.GetDifference(change.Plan, bundle, PlanEngine.GetBalance(change.Plan, bundle.Id).CountedAtSync, values.Remaining[bundle.Id]);
                        if (difference != null) change.Events.Add(difference);
                    }
                }

                if (!isPartial)
                {
                    change.Plan.State.Sync = new PlanSyncState { LastSuccessAt = change.Now, LastAttemptAt = change.Now };
                    change.Plan.State.Notified.Remove("sync");
                }
                change.IsChanged = isApplied = true;
                return Task.CompletedTask;
            });
            return isApplied;
        }

        public Task RecordSyncFailure(string phoneNumberId, string code, string? message, bool countsAsFailure, bool isPartial = false)
        {
            return Change(phoneNumberId, change =>
            {
                var sync = change.Plan.State.Sync;
                sync.LastAttemptAt = change.Now;
                sync.Code = code;
                sync.Message = message;
                sync.IsPartial = isPartial;
                if (countsAsFailure) sync.Failures++;
                change.IsChanged = true;
                return Task.CompletedTask;
            });
        }

        public async Task RefreshPlans()
        {
            foreach (var plan in await _store.GetPlans())
            {
                await Change(plan.PhoneNumberId, _ => Task.CompletedTask);
            }
        }

        public async Task PublishPlan(string phoneNumberId)
        {
            if (!_liveEventsManager.HasConnections) return;
            var item = await GetPlan(phoneNumberId);
            if (item.Success) _liveEventsManager.Publish("plan.updated", item.Data!);
        }

        private async Task<FunctionReturnResult> Allow(string phoneNumberId, PlanServiceEnum service, string useId, string? destination, bool isIncoming, long amount)
        {
            var result = new FunctionReturnResult { Success = true };
            await Change(phoneNumberId, change =>
            {
                var use = change.Plan.State.ActiveUses.FirstOrDefault(u => u.Id == useId) ?? NewUse(change.Plan, service, useId, destination, isIncoming, change.Now);
                long covered = PlanEngine.GetCovered(use);
                string? code = PlanEngine.Reserve(change.Plan, use, amount, change.Now);
                change.IsChanged = code == null && PlanEngine.GetCovered(use) != covered;
                if (code != null)
                {
                    result.Success = false;
                    result.Code = code;
                    result.Message = PlanView.GetRefusal(code);
                }
                return Task.CompletedTask;
            });
            return result;
        }

        private static PlanUse NewUse(PlanData plan, PlanServiceEnum service, string id, string? number, bool isIncoming, DateTime now)
        {
            var use = new PlanUse { Id = id, Service = service, IsIncoming = isIncoming, StartedAt = now };
            if (service != PlanServiceEnum.Data) PlanDestination.Set(use, number, plan.HomeCountry);
            return use;
        }

        private class PlanChange
        {
            public PlanData Plan { get; set; } = null!;
            public DateTime Now { get; set; }
            public bool IsChanged { get; set; } = false;
            public List<PlanEvent> Events { get; } = new List<PlanEvent>();
        }

        private async Task<bool> Change(string phoneNumberId, Func<PlanChange, Task> action, Func<PlanData>? create = null)
        {
            var change = new PlanChange { Now = _clock() };
            PlanNumber? number;

            var planLock = GetLock(phoneNumberId);
            await planLock.WaitAsync();
            try
            {
                var plan = await _store.GetPlan(phoneNumberId);
                if (plan == null && create == null) return false;

                number = await _numbers.GetNumber(phoneNumberId);
                if (plan == null)
                {
                    change.Plan = create!();
                    change.IsChanged = true;
                }
                else
                {
                    change.Plan = plan;
                    if (number != null) plan.HomeCountry = number.HomeCountry;
                    if (PlanEvents.UpgradeKeys(plan)) change.IsChanged = true;
                    if (PlanEngine.Advance(plan, change.Now))
                    {
                        change.IsChanged = true;
                        if (!plan.State.IsRenewalUnconfirmed) change.Events.Add(new PlanEvent { Type = PlanEvents.Renewed, Severity = "info", Title = "Plan renewed", Message = $"{plan.Config.Name} started a new cycle." });
                    }
                    await action(change);
                }

                var events = PlanEvents.Collect(change.Plan, change.Now);
                change.Events.AddRange(events);
                if (!change.IsChanged && events.Count == 0 && change.Plan.PendingEntries.Count == 0) return true;

                change.Plan.UpdatedAt = change.Now;
                await _store.SavePlan(change.Plan);
                if (change.Plan.PendingEntries.Count > 0)
                {
                    await _store.AddEntries(change.Plan.PendingEntries);
                    change.Plan.PendingEntries = new List<PlanLedgerEntry>();
                    await _store.SavePlan(change.Plan);
                }
            }
            finally
            {
                planLock.Release();
            }

            if (number == null) return true;
            if (_liveEventsManager.HasConnections) _liveEventsManager.Publish("plan.updated", ToItem(number, change.Plan));
            foreach (var planEvent in change.Events)
            {
                try { await _notifier.NotifyPlan(number, change.Plan, planEvent); }
                catch (Exception ex) { _logger.LogError(ex, "Error sending a plan notification"); }
            }
            return true;
        }

        private PlanItemModel ToItem(PlanNumber number, PlanData? plan)
        {
            if (plan != null) PlanEngine.Advance(plan, _clock());
            return new PlanItemModel
            {
                PhoneNumberId = number.Id,
                PhoneNumberName = number.Name,
                ModemIMEI = number.ModemIMEI,
                Plan = plan?.Config,
                State = plan == null ? null : PlanView.Build(plan, _clock(), IsCheckRunning(number.Id))
            };
        }

        private SemaphoreSlim GetLock(string phoneNumberId)
        {
            return _locks.GetOrAdd(phoneNumberId, _ => new SemaphoreSlim(1, 1));
        }

        private static FunctionReturnResult<T> Fail<T>(string code, string message)
        {
            return new FunctionReturnResult<T> { Code = code, Message = message };
        }
    }
}
