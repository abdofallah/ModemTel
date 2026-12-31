using Microsoft.Extensions.Logging;
using MTCore.Entities.Helpers;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Events;
using MTCore.Entities.Phone.Plan;
using MTCore.Interfaces.Modem;
using MTCore.Models.Phone.Plan;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Live;
using MTInfrastructure.Managers.Modem;
using MTInfrastructure.Plans;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;

namespace MTInfrastructure.Managers.Phone
{
    public class BalanceCheckManager
    {
        public const string Running = "Running";
        public const string Waiting = "Waiting";
        public const string Succeeded = "Succeeded";
        public const string Failed = "Failed";
        public const string Partial = "Partial";
        public const string Canceled = "Canceled";

        public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(15);
        private static readonly TimeSpan MaxInterval = TimeSpan.FromHours(24);
        private static readonly TimeSpan KeepRuns = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan MaxRunTime = TimeSpan.FromMinutes(20);
        private static readonly TimeSpan MaxTimeOn2G = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan MaxReplyTime = TimeSpan.FromSeconds(75);
        private static readonly TimeSpan RegisterAfterRestore = TimeSpan.FromSeconds(30);

        private readonly PlanManager _planManager;
        private readonly IPlanNumbers _numbers;
        private readonly BalanceCheckGate _gate;
        private readonly NetworkModeSwitcher _networkModeSwitcher;
        private readonly Func<string, IModemManager?> _getModem;
        private readonly Func<string, Task<bool>> _hasActiveCall;
        private readonly Func<string, Task> _notifyRestoreFailed;
        private readonly LiveEventsManager _liveEventsManager;
        private readonly ILogger<BalanceCheckManager> _logger;
        private readonly ConcurrentDictionary<string, CheckRun> _runs = new ConcurrentDictionary<string, CheckRun>();

        public BalanceCheckManager(
            PlanManager planManager,
            IPlanNumbers numbers,
            BalanceCheckGate gate,
            NetworkModeSwitcher networkModeSwitcher,
            Func<string, IModemManager?> getModem,
            Func<string, Task<bool>> hasActiveCall,
            Func<string, Task> notifyRestoreFailed,
            LiveEventsManager liveEventsManager,
            ILogger<BalanceCheckManager> logger)
        {
            _planManager = planManager;
            _numbers = numbers;
            _gate = gate;
            _networkModeSwitcher = networkModeSwitcher;
            _getModem = getModem;
            _hasActiveCall = hasActiveCall;
            _notifyRestoreFailed = notifyRestoreFailed;
            _liveEventsManager = liveEventsManager;
            _logger = logger;

            _planManager.IsCheckRunning = id => _runs.Values.Any(r => r.Model.PhoneNumberId == id && r.Model.Status == Running);
        }

        public TimeSpan SmsPartWait { get; init; } = TimeSpan.FromSeconds(10);
        public TimeSpan SmsLastPartWait { get; init; } = TimeSpan.FromSeconds(4);

        private class CheckRun
        {
            public PlanRunModel Model { get; init; } = new PlanRunModel();
            public List<PlanSyncMethod> Methods { get; init; } = new List<PlanSyncMethod>();
            public PlanConfig Config { get; init; } = new PlanConfig();
            public PlanSnapshot Snapshot { get; init; } = new PlanSnapshot();
            public Dictionary<string, long> Totals { get; init; } = new Dictionary<string, long>();
            public IModemManager Modem { get; init; } = null!;
            public BalanceCheckSession Session { get; init; } = null!;
            public CancellationTokenSource Cancel { get; } = new CancellationTokenSource();
            public Channel<UssdEventArgs> UssdReplies { get; } = Channel.CreateUnbounded<UssdEventArgs>();
            public Channel<MessageEventArgs> SmsReplies { get; } = Channel.CreateUnbounded<MessageEventArgs>();
            public PlanValues Values { get; } = new PlanValues();
            public bool IsContradictory { get; set; } = false;
        }

        private class CheckFailedException : Exception
        {
            public string Code { get; }

            public CheckFailedException(string code, string message) : base(message)
            {
                Code = code;
            }
        }

        public async Task<FunctionReturnResult<PlanRunModel>> StartSync(string phoneNumberId, bool isLimited = false)
        {
            var number = await _numbers.GetNumber(phoneNumberId);
            if (number == null) return StartFailure("NOT_FOUND", "Phone number not found");

            var plan = await _planManager.GetPlanData(phoneNumberId);
            if (plan == null) return StartFailure("NO_PLAN", "This phone number has no plan");
            if (plan.Config.SyncMethods.Count == 0) return StartFailure("NO_METHODS", "This plan has no balance check yet");
            if (isLimited && DateTime.UtcNow - plan.State.Sync.LastAttemptAt < MinInterval) return StartFailure("TOO_SOON", "The balance was checked less than 15 minutes ago");

            return await Start(number, plan, plan.Config, plan.Config.SyncMethods, false);
        }

        public async Task<FunctionReturnResult<PlanRunModel>> StartTest(string phoneNumberId, PlanTestRequestModel request)
        {
            var number = await _numbers.GetNumber(phoneNumberId);
            if (number == null) return StartFailure("NOT_FOUND", "Phone number not found");

            var plan = await _planManager.GetPlanData(phoneNumberId);
            var config = plan?.Config ?? new PlanConfig();
            if (request.Bundles != null)
            {
                config.Bundles = request.Bundles.Where(b => b != null).ToList();
                PlanValidator.Normalize(config.Bundles);
                string? bundleProblem = PlanValidator.CheckBundles(config.Bundles);
                if (bundleProblem != null) return StartFailure("INVALID_METHOD", bundleProblem);
            }

            if (request.Method == null) return StartFailure("INVALID_METHOD", "Enter how to check the balance");
            if (string.IsNullOrWhiteSpace(request.Method.Name)) request.Method.Name = "Test";
            string? problem = PlanValidator.CheckMethod(request.Method, config.Bundles);
            if (problem != null) return StartFailure("INVALID_METHOD", problem);

            return await Start(number, plan, config, new List<PlanSyncMethod> { request.Method }, true);
        }

        public FunctionReturnResult<PlanRunModel> GetRun(string runId)
        {
            RemoveOldRuns();
            return _runs.TryGetValue(runId, out var run)
                ? new FunctionReturnResult<PlanRunModel> { Success = true, Data = Copy(run) }
                : new FunctionReturnResult<PlanRunModel> { Code = "GetPlanRun:NOT_FOUND", Message = "This balance check is no longer available" };
        }

        public FunctionReturnResult CancelRun(string runId)
        {
            if (!_runs.TryGetValue(runId, out var run)) return new FunctionReturnResult { Code = "CancelPlanRun:NOT_FOUND", Message = "This balance check is no longer available" };
            run.Cancel.Cancel();
            return new FunctionReturnResult { Success = true };
        }

        public async Task<FunctionReturnResult<PlanItemModel>> ApplyRun(string runId)
        {
            if (!_runs.TryGetValue(runId, out var run)) return ApplyFailure("NOT_FOUND", "This balance check is no longer available");

            if (!run.Model.IsTest || run.Model.Status != Succeeded || !HasValues(run.Values)) return ApplyFailure("NOT_READY", "Only a finished test with values can be used");

            try
            {
                string phoneNumberId = run.Model.PhoneNumberId;
                if (!await _planManager.ApplySync(phoneNumberId, run.Values, run.Snapshot, run.Model.StartedAt, true))
                {
                    return ApplyFailure("PLAN_CHANGED", "The plan changed after this test. Save the plan and test again");
                }
                return await _planManager.GetPlan(phoneNumberId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error using the values of a balance check");
                return ApplyFailure("FAILED", "Could not use the values");
            }
        }

        public async Task StartDueChecks()
        {
            RemoveOldRuns();
            foreach (var plan in await _planManager.GetAllPlanData())
            {
                if (!IsDue(plan, DateTime.UtcNow)) continue;
                var result = await StartSync(plan.PhoneNumberId);
                if (!result.Success) _logger.LogDebug($"A planned balance check did not start: {result.Code}");
            }
        }

        public static bool IsDue(PlanData plan, DateTime now)
        {
            var sync = plan.State.Sync;
            if (plan.Config.SyncMethods.Count == 0) return false;

            var wait = TimeSpan.FromTicks(Math.Min(MaxInterval.Ticks, MinInterval.Ticks << Math.Clamp(sync.Failures, 0, 7)));
            if (now - sync.LastAttemptAt < wait) return false;

            if (plan.State.IsRenewalUnconfirmed)
            {
                bool wasTried = sync.LastAttemptAt >= plan.State.CycleEnd && sync.Code != NetworkModeSwitcher.Interrupted;
                if (!wasTried || now - sync.LastAttemptAt >= MaxInterval) return true;
            }

            var schedule = plan.Config.Schedule;
            if (schedule.EveryHours > 0 && (sync.LastAttemptAt == null || now - sync.LastAttemptAt >= TimeSpan.FromHours(schedule.EveryHours))) return true;
            return schedule.AfterUses > 0 && sync.UsesSinceSync >= schedule.AfterUses;
        }

        public async Task RestoreNetworks()
        {
            await Task.WhenAll((await _networkModeSwitcher.GetPendingRestores()).Select(RestorePendingNetwork));
        }

        private async Task RestorePendingNetwork(string imei)
        {
            if (!_networkModeSwitcher.CanRestore(imei, DateTime.UtcNow)) return;

            var modem = _getModem(imei);
            if (modem == null || modem.State != ModemStateEnum.Ready) return;

            var session = _gate.TryStartCheck(imei);
            if (session == null) return;
            try
            {
                if (modem.IsUssdSessionActive || await IsInCall(modem) || !_gate.TrySwitchNetwork(session)) return;
                await RestoreNetwork(modem, session, _networkModeSwitcher.HasRestoreFailed(imei));
            }
            finally
            {
                _gate.EndCheck(session);
            }
        }

        private async Task<FunctionReturnResult<PlanRunModel>> Start(PlanNumber number, PlanData? plan, PlanConfig config, List<PlanSyncMethod> methods, bool isTest)
        {
            RemoveOldRuns();
            var modem = number.ModemIMEI == null ? null : _getModem(number.ModemIMEI);
            if (modem == null) return StartFailure("NOT_CONNECTED", "The modem of this phone number is not connected");
            if (modem.State != ModemStateEnum.Ready || modem.SimState != ModemSimStateEnum.Ready) return StartFailure("NOT_READY", "The modem or its SIM card is not ready");

            var session = _gate.TryStartCheck(modem.IMEI);
            if (session == null) return StartFailure("BUSY", "The modem is busy with a call, a message or another balance check");

            bool isStarted = false;
            try
            {
                if (await IsInCall(modem)) return StartFailure("IN_CALL", "The modem is in a call");
                if (modem.IsUssdSessionActive) return StartFailure("BUSY", "A USSD session is open on this modem");

                var run = new CheckRun
                {
                    Model = new PlanRunModel
                    {
                        PhoneNumberId = number.Id,
                        IsTest = isTest,
                        Status = Running,
                        Step = "Starting",
                        Methods = methods.Select(m => new PlanRunMethodModel { Id = m.Id, Name = m.Name, Status = Waiting }).ToList()
                    },
                    Methods = methods,
                    Config = config,
                    Snapshot = plan == null ? new PlanSnapshot() : PlanEngine.TakeSnapshot(plan),
                    Totals = plan == null
                        ? new Dictionary<string, long>()
                        : plan.State.Balances.Where(b => b.Amount != null).ToDictionary(b => b.BundleId, b => b.Amount!.Value + b.RolledOver),
                    Modem = modem,
                    Session = session
                };
                _runs[run.Model.Id] = run;
                isStarted = true;

                var model = Copy(run);
                Task.Run(() => Execute(run)).FireAndForget(_logger);
                return new FunctionReturnResult<PlanRunModel> { Success = true, Data = model };
            }
            finally
            {
                if (!isStarted) _gate.EndCheck(session);
            }
        }

        private async Task Execute(CheckRun run)
        {
            void OnUssd(object? sender, UssdEventArgs args) => run.UssdReplies.Writer.TryWrite(args);
            void OnMessage(object? sender, MessageEventArgs args)
            {
                if (!args.IsIncomplete) run.SmsReplies.Writer.TryWrite(args);
            }
            void OnCall(object? sender, CallEventArgs args) => run.Session.Interrupt();

            string status = Succeeded;
            string? code = null;
            string? message = null;

            run.Modem.OnUssdResponse += OnUssd;
            run.Modem.OnIncomingMessage += OnMessage;
            run.Modem.OnIncomingCall += OnCall;
            try
            {
                Publish(run);
                await PublishPlan(run);
                await RunMethods(run);
            }
            catch (CheckFailedException ex)
            {
                bool isInterrupted = run.Session.Interrupted.IsCancellationRequested && ex.Code is ("SEND_FAILED" or "NO_REPLY");
                (status, code, message) = isInterrupted ? Interruption() : (Failed, ex.Code, ex.Message);
            }
            catch (OperationCanceledException)
            {
                (status, code, message) = run.Cancel.IsCancellationRequested ? (Canceled, "CANCELED", "The balance check was canceled")
                    : run.Session.Interrupted.IsCancellationRequested ? Interruption()
                    : (Failed, "TIMEOUT", "The balance check took too long");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during a balance check");
                (status, code, message) = (Failed, "FAILED", "The balance check failed");
            }
            finally
            {
                run.Modem.OnUssdResponse -= OnUssd;
                run.Modem.OnIncomingMessage -= OnMessage;
                await CleanUp(run);
                run.Modem.OnIncomingCall -= OnCall;
                _gate.EndCheck(run.Session);
            }

            if (!run.Model.IsTest)
            {
                try
                {
                    bool isPartial = code != null && status == Failed && !run.IsContradictory && HasValues(run.Values);
                    if (code == null || isPartial)
                    {
                        if (!await _planManager.ApplySync(run.Model.PhoneNumberId, run.Values, run.Snapshot, run.Model.StartedAt, false, isPartial))
                        {
                            (status, code, message) = (Failed, "PLAN_CHANGED", "The plan changed during the balance check, so nothing was changed");
                        }
                        else if (isPartial)
                        {
                            (status, message) = (Partial, $"The values that were found are saved. {message}");
                        }
                    }
                    if (code != null) await _planManager.RecordSyncFailure(run.Model.PhoneNumberId, code, message, status is Failed or Partial && code is not (NetworkModeSwitcher.Interrupted or "PLAN_CHANGED"), status == Partial);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error storing the result of a balance check");
                    (status, code, message) = (Failed, "FAILED", "The result of the balance check could not be stored");
                }
            }

            Update(run, model =>
            {
                foreach (var method in model.Methods.Where(m => m.Status == Running)) method.Status = status == Partial ? Failed : status;
                model.Status = status;
                model.Step = null;
                model.Code = code;
                model.Message = message;
                model.FinishedAt = DateTime.UtcNow;
            });
            await PublishPlan(run);
        }

        private async Task RunMethods(CheckRun run)
        {
            using var timeout = new CancellationTokenSource(MaxRunTime);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, run.Cancel.Token, run.Session.Interrupted);

            var failures = new List<(string Code, string Message)>();
            bool switchTo2G = await _networkModeSwitcher.IsEnabled(run.Modem);
            foreach (var method in run.Methods.OrderBy(m => m.Type == PlanSyncTypeEnum.Ussd))
            {
                stop.Token.ThrowIfCancellationRequested();
                var methodModel = run.Model.Methods.First(m => m.Id == method.Id);
                if (method.Type == PlanSyncTypeEnum.Ussd && switchTo2G)
                {
                    switchTo2G = false;
                    timeout.CancelAfter(MaxTimeOn2G);
                    Update(run, model => model.Step = "Switching to 2G");
                    string? problem = await _networkModeSwitcher.SwitchTo2G(run.Modem, () => _gate.TrySwitchNetwork(run.Session), stop.Token);
                    if (problem == NetworkModeSwitcher.Interrupted) run.Session.Interrupt();
                    stop.Token.ThrowIfCancellationRequested();
                    if (problem != null) throw new CheckFailedException(problem, problem == NetworkModeSwitcher.No2G ? "There is no 2G network here" : "The modem could not be switched to 2G safely");
                }

                Update(run, _ => methodModel.Status = Running);
                try
                {
                    await RunMethod(run, method, methodModel, stop.Token);
                }
                catch (CheckFailedException ex) when (!run.IsContradictory && !run.Session.Interrupted.IsCancellationRequested)
                {
                    Update(run, _ => (methodModel.Status, methodModel.Code, methodModel.Message) = (Failed, ex.Code, ex.Message));
                    failures.Add((ex.Code, $"{method.Name}: {ex.Message}"));
                    if (method.Type == PlanSyncTypeEnum.Ussd && ex.Code is ("SEND_FAILED" or "NO_REPLY")) break;
                }
            }
            if (failures.Count > 0) throw new CheckFailedException(failures[0].Code, string.Join(". ", failures.Select(f => f.Message)));
        }

        private async Task RunMethod(CheckRun run, PlanSyncMethod method, PlanRunMethodModel methodModel, CancellationToken cancellationToken)
        {
            var (text, isWholeReply) = method.Type == PlanSyncTypeEnum.Ussd
                ? await RunUssd(run, methodModel, method.Ussd!, cancellationToken)
                : (await RunSms(run, methodModel, method.Sms!, cancellationToken), false);

            var reading = PlanRules.Read(run.Config, method.Rules, text, run.Totals, isWholeReply);
            Update(run, _ =>
            {
                methodModel.Text = text;
                methodModel.Rules = reading.Rules;
                methodModel.Status = reading.Code == null ? Succeeded : Failed;
            });
            if (reading.Code != PlanRules.Conflict && !PlanRules.Merge(run.Values, reading.Values))
            {
                run.IsContradictory = true;
                throw new CheckFailedException(PlanRules.Conflict, "Two balance checks found different values for the same thing, so nothing was saved");
            }
            if (reading.Code != null) throw new CheckFailedException(reading.Code, reading.Message!);
        }

        private static bool HasValues(PlanValues values)
        {
            return values.Remaining.Count > 0 || values.BundleExpiry.Count > 0 || values.Credit != null || values.PlanExpiry != null;
        }
        private async Task<(string Text, bool IsWhole)> RunUssd(CheckRun run, PlanRunMethodModel methodModel, PlanUssdRequest request, CancellationToken cancellationToken)
        {
            await EndUssdSession(run.Modem);
            if (run.Modem.IsUssdSessionActive) throw new CheckFailedException("SEND_FAILED", "The menu before this one could not be closed, so nothing was sent");

            var page = await SendUssd(run, methodModel, request.Code, cancellationToken);
            foreach (var step in request.Steps)
            {
                if (!PlanReply.IsExpected(page.Message, step.Answer, step.Expect, step.PageText))
                {
                    throw new CheckFailedException("MENU_CHANGED", $"The option \"{step.Answer}. {step.Expect}\" is not on this page, so nothing was sent");
                }
                if (!page.IsSessionActive) throw new CheckFailedException("MENU_ENDED", "The network closed the menu before the last step");
                page = await SendUssd(run, methodModel, step.Answer, cancellationToken);
            }

            var pages = new List<string> { page.Message };
            var next = request.NextPage;
            for (int i = 0; next != null && i < next.MaxPages && page.IsSessionActive && PlanReply.IsExpected(page.Message, next.Answer, next.Expect); i++)
            {
                page = await SendUssd(run, methodModel, next.Answer, cancellationToken);
                if (pages.Any(p => PlanReply.IsSamePage(p, page.Message))) break;
                pages.Add(page.Message);
            }

            await EndUssdSession(run.Modem);
            return (PlanReply.Join(pages), !PlanReply.HasMorePages(page.Message, next?.Answer));
        }

        private async Task<UssdEventArgs> SendUssd(CheckRun run, PlanRunMethodModel methodModel, string text, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            while (run.UssdReplies.Reader.TryRead(out _)) { }

            Update(run, model =>
            {
                model.Step = "Waiting for the network";
                if (methodModel.Pages.Count > 0) methodModel.Pages[^1].Answer = text;
            });

            var (isSent, _) = await run.Modem.SendUssdCodeAsync(text);
            if (!isSent) throw new CheckFailedException("SEND_FAILED", "The modem refused the USSD request");

            var reply = await Read(run.UssdReplies.Reader, MaxReplyTime, cancellationToken);
            if (reply is not { IsNetworkText: true }) throw new CheckFailedException("NO_REPLY", reply?.Message ?? "The network did not answer");

            Update(run, _ => methodModel.Pages.Add(new PlanRunPageModel { Text = reply.Message, Options = PlanReply.GetOptions(reply.Message) }));
            return reply;
        }

        private async Task<string> RunSms(CheckRun run, PlanRunMethodModel methodModel, PlanSmsRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            while (run.SmsReplies.Reader.TryRead(out _)) { }

            if (SmsParts.Count(request.Text) > 1) throw new CheckFailedException("TEXT_TOO_LONG", "The text does not fit into one SMS, so nothing was sent");

            Update(run, model => model.Step = "Sending the SMS");
            var sent = await run.Modem.SendMessageAsync(request.Number, request.Text);
            if (!sent.Success && sent.Code != "NOT_CONFIRMED") throw new CheckFailedException("SEND_FAILED", sent.Message ?? "The SMS could not be sent");

            Update(run, model => model.Step = "Waiting for the SMS reply");
            var parts = new List<string>();
            var canContinue = new List<bool>();
            DateTime end = DateTime.UtcNow.AddSeconds(request.WaitSeconds);
            while (true)
            {
                var wait = parts.Count == 0 ? end - DateTime.UtcNow : canContinue[^1] && PlanReply.IsFullPart(parts[^1]) ? SmsPartWait : SmsLastPartWait;
                var message = wait <= TimeSpan.Zero ? null : await Read(run.SmsReplies.Reader, wait, cancellationToken);
                if (message == null) break;
                if (!PlanReply.IsSender(message.PhoneNumber, request.Sender)) continue;

                string text = message.Message.Replace("\r\n", "\n").Replace('\r', '\n');
                parts.Add(text);
                canContinue.Add(message.CanBePart);
                Update(run, _ => methodModel.Pages.Add(new PlanRunPageModel { Text = text }));
            }

            if (parts.Count == 0) throw new CheckFailedException("NO_REPLY", $"No reply from {request.Sender} arrived in {request.WaitSeconds} seconds");
            return PlanReply.JoinMessages(parts, canContinue);
        }

        private async Task CleanUp(CheckRun run)
        {
            try
            {
                await EndUssdSession(run.Modem);
                if (!await _networkModeSwitcher.IsRestorePending(run.Modem.IMEI)) return;
                if (await ShouldStopRestoring(run.Modem)) return;

                Update(run, model => model.Step = "Switching back to the normal network");
                await RestoreNetwork(run.Modem, run.Session, false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error cleaning up after a balance check");
            }
        }

        private async Task RestoreNetwork(IModemManager modem, BalanceCheckSession session, bool isRetry)
        {
            var timeout = isRetry ? TimeSpan.Zero : _networkModeSwitcher.RestoreTimeout;
            var result = await _networkModeSwitcher.Restore(modem, timeout, () => ShouldStopRestoring(modem));
            if (result == NetworkRestoreResult.Restored)
            {
                try { await _networkModeSwitcher.WaitUntilRegistered(modem, false, RegisterAfterRestore, session.Interrupted); }
                catch (OperationCanceledException) { }
            }
            else if (result == NetworkRestoreResult.Failed && _networkModeSwitcher.RecordRestoreFailure(modem.IMEI, isRetry))
            {
                await _notifyRestoreFailed(modem.IMEI);
            }
        }

        private async Task<bool> ShouldStopRestoring(IModemManager modem)
        {
            return _getModem(modem.IMEI) != modem || _gate.IsInUse(modem.IMEI) || await IsInCall(modem);
        }

        private async Task<bool> IsInCall(IModemManager modem)
        {
            return modem.IsInCall || modem.RingingIncomingCall != null || await _hasActiveCall(modem.IMEI);
        }

        private static async Task EndUssdSession(IModemManager modem)
        {
            for (int attempt = 0; attempt < 2 && modem.IsUssdSessionActive; attempt++) await modem.CancelUssdSessionAsync();
        }

        private static async Task<T?> Read<T>(ChannelReader<T> reader, TimeSpan timeout, CancellationToken cancellationToken) where T : class
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            try
            {
                return await reader.ReadAsync(limit.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }
        }

        private async Task PublishPlan(CheckRun run)
        {
            try { await _planManager.PublishPlan(run.Model.PhoneNumberId); }
            catch (Exception ex) { _logger.LogError(ex, "Error publishing a plan"); }
        }

        private void Update(CheckRun run, Action<PlanRunModel> change)
        {
            lock (run.Model) change(run.Model);
            Publish(run);
        }

        private void Publish(CheckRun run)
        {
            if (_liveEventsManager.HasConnections) _liveEventsManager.Publish("plan.run", Copy(run));
        }

        private static PlanRunModel Copy(CheckRun run)
        {
            lock (run.Model) return JsonSerializer.Deserialize<PlanRunModel>(JsonSerializer.SerializeToUtf8Bytes(run.Model))!;
        }

        private void RemoveOldRuns()
        {
            foreach (var (id, run) in _runs)
            {
                if (run.Model.FinishedAt < DateTime.UtcNow - KeepRuns) _runs.TryRemove(id, out _);
            }
        }

        private static (string, string?, string?) Interruption()
        {
            return (Failed, NetworkModeSwitcher.Interrupted, "A call or a message needed the modem");
        }

        private static FunctionReturnResult<PlanRunModel> StartFailure(string code, string message)
        {
            return new FunctionReturnResult<PlanRunModel> { Code = $"StartPlanRun:{code}", Message = message };
        }

        private static FunctionReturnResult<PlanItemModel> ApplyFailure(string code, string message)
        {
            return new FunctionReturnResult<PlanItemModel> { Code = $"ApplyPlanRun:{code}", Message = message };
        }
    }
}
