using Microsoft.Extensions.Logging;
using MTCore.Entities.Webhook;
using MTInfrastructure.Repositories.Webhook;

namespace MTInfrastructure.Managers.Webhook
{
    public enum WebhookResultEnum { Delivered, TryAgain, Refused }

    public record WebhookAnswer(WebhookResultEnum Result, string Code);

    public class WebhookOutbox
    {
        private const int MaxSends = 8;
        private const int MaxSendsPerReceiver = 2;
        private const int TriesInOrder = 3;
        private static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);
        private static readonly TimeSpan RestartSpacing = TimeSpan.FromMilliseconds(200);
        private static readonly TimeSpan[] Pauses =
        {
            TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromHours(1), TimeSpan.FromHours(6)
        };

        private readonly IWebhookEventStore _store;
        private readonly ILogger _logger;
        private readonly object _lock = new object();
        private readonly List<WebhookEventData> _events = new List<WebhookEventData>();
        private readonly Dictionary<string, string> _running = new Dictionary<string, string>();
        private readonly HashSet<string> _replaced = new HashSet<string>();
        private bool _isPumping;
        private bool _isPumpWanted;
        private bool _isLimitLogged;

        public WebhookOutbox(IWebhookEventStore store, ILogger logger)
        {
            _store = store;
            _logger = logger;
        }

        public required Func<string, string, Task<WebhookAnswer>> Send { get; init; }
        public required Func<WebhookEventData, Task<string?>> GetAddress { get; init; }
        public required Func<WebhookEventData, Task<string?>> GetBody { get; init; }
        public required Func<WebhookEventData, WebhookAnswer, bool, Task> OnResult { get; init; }
        public Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;
        public int MaxEvents { get; init; } = 10000;

        public int Count
        {
            get { lock (_lock) return _events.Count; }
        }

        public async Task Start()
        {
            var saved = (await _store.GetAll()).OrderBy(e => e.CreatedAt).ThenBy(e => e.Id, StringComparer.Ordinal).ToList();
            var outdated = saved.Where(e => e.Kind == WebhookEventKindEnum.MessageReceived)
                .GroupBy(e => e.SubjectId).SelectMany(g => g.SkipLast(1)).Select(e => e.Id).ToHashSet();
            var start = Clock();
            int waiting = 0;
            lock (_lock)
            {
                var known = _events.Select(e => e.Id).ToHashSet();
                foreach (var webhookEvent in saved.Where(e => !outdated.Contains(e.Id) && !known.Contains(e.Id)))
                {
                    var earliest = start + RestartSpacing * waiting++;
                    if (webhookEvent.NextTryAt < earliest) webhookEvent.NextTryAt = earliest;
                    _events.Add(webhookEvent);
                }
            }
            await DeleteSaved(outdated);
        }

        public async Task<bool> Add(WebhookEventData webhookEvent, Func<Task<bool>>? saveSubject = null)
        {
            webhookEvent.CreatedAt = webhookEvent.NextTryAt = Clock();
            await Save(webhookEvent);

            bool isSubjectSaved = false;
            try
            {
                isSubjectSaved = saveSubject == null || await saveSubject();
            }
            finally
            {
                if (!isSubjectSaved) await DeleteSaved(new[] { webhookEvent.Id });
            }
            if (!isSubjectSaved) return false;

            var replaced = new List<string>();
            lock (_lock)
            {
                if (webhookEvent.Kind == WebhookEventKindEnum.MessageReceived)
                {
                    foreach (var earlier in _events.Where(e => e.Kind == webhookEvent.Kind && e.SubjectId == webhookEvent.SubjectId))
                    {
                        if (_running.ContainsKey(earlier.Id)) _replaced.Add(earlier.Id);
                        else replaced.Add(earlier.Id);
                    }
                    _events.RemoveAll(e => replaced.Contains(e.Id));
                }
                _events.Add(webhookEvent);
            }
            await DeleteSaved(replaced);
            _ = Pump();
            return true;
        }

        public async Task Pump()
        {
            lock (_lock)
            {
                if (_isPumping)
                {
                    _isPumpWanted = true;
                    return;
                }
                _isPumping = true;
            }

            while (true)
            {
                try
                {
                    await DropOldest();
                    await StartDue();
                }
                catch (Exception ex)
                {
                    _logger.LogError($"The waiting webhooks could not be handled ({ex.GetType().Name}).");
                }

                lock (_lock)
                {
                    if (!_isPumpWanted)
                    {
                        _isPumping = false;
                        return;
                    }
                    _isPumpWanted = false;
                }
            }
        }

        private async Task DropOldest()
        {
            var dropped = new List<string>();
            lock (_lock)
            {
                var oldest = Clock() - MaxAge;
                int tooMany = _events.Count - MaxEvents;
                foreach (var webhookEvent in _events)
                {
                    if (tooMany <= dropped.Count && webhookEvent.CreatedAt > oldest) break;
                    if (!_running.ContainsKey(webhookEvent.Id)) dropped.Add(webhookEvent.Id);
                }
                if (_events.Count == 0) _isLimitLogged = false;
                if (dropped.Count == 0) return;

                var ids = dropped.ToHashSet();
                _events.RemoveAll(e => ids.Contains(e.Id));
            }

            await DeleteSaved(dropped);
            if (_isLimitLogged) return;
            _isLimitLogged = true;
            _logger.LogWarning($"Too many webhooks wait or they wait for too long, so the oldest ones are dropped. The limits are {MaxEvents} events and {MaxAge.TotalHours:0} hours.");
        }

        private async Task StartDue()
        {
            var addresses = new Dictionary<(WebhookEventKindEnum, string?, string?), (bool IsRead, string? Url)>();
            foreach (var webhookEvent in GetDue())
            {
                var owner = (webhookEvent.Kind, webhookEvent.PhoneNumberId, webhookEvent.Url);
                if (!addresses.TryGetValue(owner, out var address)) addresses[owner] = address = await ReadAddress(webhookEvent);
                if (!address.IsRead) continue;
                if (!Uri.TryCreate(address.Url, UriKind.Absolute, out var uri))
                {
                    await DropWithoutAddress(webhookEvent);
                    continue;
                }

                string receiver = $"{uri.Scheme}://{uri.Host}:{uri.Port}";
                lock (_lock)
                {
                    if (_running.Count >= MaxSends) return;
                    if (_running.Values.Count(r => r == receiver) >= MaxSendsPerReceiver || !_events.Contains(webhookEvent)) continue;
                    _running[webhookEvent.Id] = receiver;
                }
                _ = Run(webhookEvent, address.Url!);
            }
        }

        private List<WebhookEventData> GetDue()
        {
            var now = Clock();
            var due = new List<WebhookEventData>();
            var held = new HashSet<(WebhookEventKindEnum, string)>();
            lock (_lock)
            {
                foreach (var webhookEvent in _events)
                {
                    var subject = (webhookEvent.Kind, webhookEvent.SubjectId);
                    bool isRunning = _running.ContainsKey(webhookEvent.Id);
                    if (!isRunning && webhookEvent.NextTryAt <= now && !held.Contains(subject)) due.Add(webhookEvent);
                    if (webhookEvent.Kind == WebhookEventKindEnum.MessageReceived ? isRunning : webhookEvent.Tries < TriesInOrder) held.Add(subject);
                }
            }
            return due;
        }

        private async Task<(bool IsRead, string? Url)> ReadAddress(WebhookEventData webhookEvent)
        {
            try
            {
                return (true, await GetAddress(webhookEvent));
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"The address of a webhook could not be read ({ex.GetType().Name}). It is tried again.");
                return (false, null);
            }
        }

        private async Task DropWithoutAddress(WebhookEventData webhookEvent)
        {
            List<string> dropped;
            lock (_lock)
            {
                dropped = _events.Where(e => e.Kind == webhookEvent.Kind && e.PhoneNumberId == webhookEvent.PhoneNumberId && e.Url == webhookEvent.Url && !_running.ContainsKey(e.Id)).Select(e => e.Id).ToList();
                var ids = dropped.ToHashSet();
                _events.RemoveAll(e => ids.Contains(e.Id));
            }
            if (dropped.Count == 0) return;
            await DeleteSaved(dropped);
            _logger.LogWarning($"{dropped.Count} waiting webhooks were dropped, because there is no webhook address for them any more.");
        }

        private async Task Run(WebhookEventData webhookEvent, string url)
        {
            WebhookAnswer? answer;
            try
            {
                string? body = await GetBody(webhookEvent);
                answer = body == null ? null : await Send(url, body);
            }
            catch (Exception ex)
            {
                answer = new WebhookAnswer(WebhookResultEnum.TryAgain, ex.GetType().Name);
            }

            bool isFinished;
            bool isReplaced;
            lock (_lock)
            {
                _running.Remove(webhookEvent.Id);
                webhookEvent.Tries++;
                isReplaced = _replaced.Remove(webhookEvent.Id);
                isFinished = isReplaced || answer is not { Result: WebhookResultEnum.TryAgain } || webhookEvent.Tries > Pauses.Length;
                if (isFinished) _events.Remove(webhookEvent);
                else webhookEvent.NextTryAt = Clock() + Pauses[webhookEvent.Tries - 1];
            }

            if (isFinished) await DeleteSaved(new[] { webhookEvent.Id });
            else await Save(webhookEvent);

            if (answer != null && !isReplaced) await Report(webhookEvent, answer, isFinished);
            await Pump();
        }

        private async Task Report(WebhookEventData webhookEvent, WebhookAnswer answer, bool isFinished)
        {
            if (isFinished && answer.Result != WebhookResultEnum.Delivered)
            {
                _logger.LogWarning($"{webhookEvent.Kind} {webhookEvent.SubjectId}: the webhook \"{webhookEvent.Status}\" was not delivered after {webhookEvent.Tries} {(webhookEvent.Tries == 1 ? "try" : "tries")} ({answer.Code}).");
            }
            try
            {
                await OnResult(webhookEvent, answer, isFinished);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"The result of a webhook could not be stored ({ex.GetType().Name}).");
            }
        }

        private async Task Save(WebhookEventData webhookEvent)
        {
            try
            {
                await _store.Save(webhookEvent);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"A webhook could not be stored ({ex.GetType().Name}). It is still sent, but would be lost at a restart.");
            }
        }

        private async Task DeleteSaved(IReadOnlyCollection<string> ids)
        {
            if (ids.Count == 0) return;
            try
            {
                await _store.Delete(ids);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Finished webhooks could not be deleted ({ex.GetType().Name}). They may be sent again after a restart.");
            }
        }
    }
}
