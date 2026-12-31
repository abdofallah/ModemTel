using Microsoft.Extensions.Logging;
using MTCore.Entities.Phone.Message;
using MTInfrastructure.Helpers;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace MTInfrastructure.Managers.Phone
{
    public enum SmsSaveResultEnum { Saved, Discard, Keep, NoNumber }
    public enum SmsStorageLevelEnum { Fine, NearlyFull, Full }

    public record StoredSms(int Index, string Hex, bool IsReceived = true);
    public record StoredSmsList(List<StoredSms> Items, bool IsReadable, int? Used);
    public record SmsReadResult(bool IsRead, StoredSms? Sms);

    public interface ISmsStorage
    {
        Task<StoredSmsList?> List();
        Task<SmsReadResult> Read(int index);
        Task<bool> Delete(int index);
        Task<string?> ReadCardHash();
    }

    public interface ISmsInboxStore
    {
        Task<SmsInboxData?> Get(string storageId);
        Task Save(SmsInboxData inbox);
    }

    public class SmsFirstLists
    {
        public HashSet<string>? Known { get; set; } = null;
        public ConcurrentDictionary<int, bool> Reported { get; } = new ConcurrentDictionary<int, bool>();
    }

    public class SmsInbox
    {
        private const int NearlyFullPercent = 80;
        private static readonly TimeSpan ClockMargin = TimeSpan.FromHours(24);

        private readonly string _storageId;
        private readonly string _cardHash;
        private readonly byte[] _key;
        private readonly ISmsStorage _storage;
        private readonly ISmsInboxStore _store;
        private readonly Func<string, string, Task<SmsSaveResultEnum>> _saveSms;
        private readonly ILogger _logger;
        private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);
        private readonly ConcurrentDictionary<int, bool> _reported = new ConcurrentDictionary<int, bool>();
        private readonly HashSet<int> _pending = new HashSet<int>();
        private readonly HashSet<int> _waiting = new HashSet<int>();
        private readonly HashSet<string> _unreadable = new HashSet<string>();
        private SmsInboxData? _inbox;
        private bool _isDamageLogged;

        public SmsInbox(string storageId, ISmsStorage storage, ISmsInboxStore store, Func<string, string, Task<SmsSaveResultEnum>> saveSms, ILogger logger, string cardHash = "", byte[]? key = null)
        {
            _key = key ?? Array.Empty<byte>();
            _cardHash = cardHash;
            _storageId = storageId;
            _storage = storage;
            _store = store;
            _saveSms = saveSms;
            _logger = logger;
        }

        public Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;
        public Func<Task> PauseBetweenLists { get; init; } = () => Task.Delay(TimeSpan.FromSeconds(10));
        public SmsFirstLists FirstLists { get; init; } = new SmsFirstLists();
        public bool IsListNeeded { get; private set; } = true;
        public bool HasWork => IsListNeeded || _pending.Count > 0 || _waiting.Count > 0;
        public int ExpectedUsed { get; private set; }
        public int OldCount { get; private set; }
        public int WaitingCount => _waiting.Count;

        public Task<bool> Start() => Run(async () =>
        {
            var known = await _store.Get(_storageId);
            if (known?.CardHash == _cardHash)
            {
                _inbox = known;
                OldCount = known.Old.Count;
                return true;
            }

            var first = await ListAll();
            if (first == null) return false;
            FirstLists.Known ??= first.Select(s => Mark(s).Hash).ToHashSet();
            await PauseBetweenLists();
            var second = await ListAll();
            if (second == null || !first.SequenceEqual(second) || !await IsSameCard()) return false;

            var inbox = new SmsInboxData { StorageId = _storageId, CardHash = _cardHash, Old = second.Where(s => !HasJustArrived(s)).Select(Mark).ToList(), CreatedAt = GetStartTime(second) };
            await _store.Save(inbox);
            _inbox = inbox;
            OldCount = inbox.Old.Count;
            ExpectedUsed = second.Count;
            _pending.UnionWith(second.Where(HasJustArrived).Select(s => s.Index));
            IsListNeeded = false;
            return true;
        });

        public Task<bool> Scan() => Run(async () =>
        {
            if (_inbox == null) return false;
            var stored = await _storage.List();
            if (stored == null)
            {
                IsListNeeded = true;
                return false;
            }

            if (!stored.IsReadable && !_isDamageLogged)
            {
                _isDamageLogged = true;
                _logger.LogWarning("The list of stored SMS had lines that could not be read. These SMS are left alone.");
            }

            IsListNeeded = false;
            ExpectedUsed = stored.Items.Count;
            _waiting.Clear();
            _pending.Clear();
            _pending.UnionWith(stored.Items.Where(s => s.IsReceived && !IsOld(Mark(s))).Select(s => s.Index));
            await HandlePending();
            if (stored.IsReadable) OldCount = stored.Items.Count(s => IsOld(Mark(s)));
            return true;
        });

        public Task<bool> HandleOpen(bool hasNumber) => Run(async () =>
        {
            if (_inbox == null) return false;
            if (hasNumber)
            {
                _pending.UnionWith(_waiting);
                _waiting.Clear();
            }
            await HandlePending();
            return true;
        });

        public Task<bool> HandleNotice(int index)
        {
            if (_inbox == null) return Task.FromResult(false);
            _reported[index] = true;
            return Run(async () =>
            {
                if (!_reported.ContainsKey(index)) return true;
                if (!_pending.Contains(index) && !_waiting.Contains(index)) ExpectedUsed++;
                await Handle(index);
                return true;
            });
        }

        public void AcceptUsed(int used) => ExpectedUsed = used;

        private async Task HandlePending()
        {
            foreach (int index in _pending.OrderBy(p => p).ToList()) await Handle(index);
        }

        public static SmsStorageLevelEnum GetLevel(int used, int total)
        {
            if (total <= 0) return SmsStorageLevelEnum.Fine;
            return used >= total ? SmsStorageLevelEnum.Full : used * 100 >= total * NearlyFullPercent ? SmsStorageLevelEnum.NearlyFull : SmsStorageLevelEnum.Fine;
        }

        private async Task Handle(int index)
        {
            _pending.Add(index);
            var read = await _storage.Read(index);
            if (!read.IsRead) return;
            if (read.Sms == null)
            {
                await Forget(index);
                Finish(index);
                return;
            }

            var mark = Mark(read.Sms);
            if (!read.Sms.IsReceived || IsOld(mark))
            {
                Finish(index);
                return;
            }

            var sms = SmsPdu.Read(read.Sms.Hex);
            if (sms == null)
            {
                if (_unreadable.Add(mark.Hash)) _logger.LogWarning("A stored SMS could not be read. It is left alone.");
                Finish(index);
                return;
            }
            if (!await IsSameCard()) return;

            if (!_inbox!.Saved.Contains(mark))
            {
                var result = await _saveSms(GetMessageId(mark.Hash), read.Sms.Hex);
                if (result == SmsSaveResultEnum.Keep) return;
                if (result == SmsSaveResultEnum.NoNumber)
                {
                    _waiting.Add(index);
                    _pending.Remove(index);
                    return;
                }

                bool isReported = _reported.ContainsKey(index);
                bool canDelete = isReported || (result == SmsSaveResultEnum.Saved && IsNew(sms.Timestamp));
                if (!canDelete)
                {
                    _inbox.Old.Add(mark);
                    await _store.Save(_inbox);
                    OldCount++;
                    Finish(index);
                    _logger.LogInformation(result == SmsSaveResultEnum.Saved
                        ? "A stored SMS was saved and stays in the modem, because it may be older than the first start."
                        : "A stored SMS was not saved, because the number receives no SMS. It stays in the modem, because the modem did not report it as new.");
                    return;
                }

                _inbox.Saved.RemoveAll(m => m.Index == index);
                _inbox.Saved.Add(mark);
                await _store.Save(_inbox);
            }

            var again = await _storage.Read(index);
            if (again.Sms == null || Mark(again.Sms) != mark || !await IsSameCard()) return;
            if (!await _storage.Delete(index)) return;

            ExpectedUsed--;
            Finish(index);
            await Forget(index);
        }

        private void Finish(int index)
        {
            _pending.Remove(index);
            _waiting.Remove(index);
            _reported.TryRemove(index, out _);
        }

        private async Task<List<StoredSms>?> ListAll()
        {
            var list = await _storage.List();
            if (list == null || !list.IsReadable || list.Used != list.Items.Count) return null;
            if (list.Items.Select(s => s.Index).Distinct().Count() != list.Items.Count) return null;
            return list.Items.OrderBy(s => s.Index).ToList();
        }

        private bool HasJustArrived(StoredSms sms)
        {
            if (!sms.IsReceived) return false;
            if (FirstLists.Reported.ContainsKey(sms.Index)) return true;
            var networkTime = SmsPdu.Read(sms.Hex)?.Timestamp;
            return !FirstLists.Known!.Contains(Mark(sms).Hash) && networkTime >= Clock() - ClockMargin && networkTime <= Clock() + ClockMargin;
        }

        private DateTime GetStartTime(List<StoredSms> stored)
        {
            var newest = stored.Where(s => s.IsReceived).Select(s => SmsPdu.Read(s.Hex)?.Timestamp).Max();
            return newest > Clock() ? newest.Value : Clock();
        }

        private async Task<bool> IsSameCard() => await _storage.ReadCardHash() == _cardHash;

        private bool IsOld(SmsInboxMark mark) => _inbox!.Old.Any(m => m.Hash == mark.Hash);

        private bool IsNew(DateTime? networkTime) => networkTime >= _inbox!.CreatedAt + ClockMargin && networkTime <= Clock() + ClockMargin;

        private async Task Forget(int index)
        {
            if (_inbox!.Saved.RemoveAll(m => m.Index == index) > 0) await _store.Save(_inbox);
        }

        private async Task<bool> Run(Func<Task<bool>> action)
        {
            await _lock.WaitAsync();
            try
            {
                return await action();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Stored SMS could not be handled ({ex.GetType().Name}). They stay in the modem.");
                return false;
            }
            finally
            {
                _lock.Release();
            }
        }

        private SmsInboxMark Mark(StoredSms sms)
        {
            byte[] content = Encoding.ASCII.GetBytes(sms.Hex.Trim().ToUpperInvariant());
            return new SmsInboxMark(sms.Index, Convert.ToHexString(HMACSHA256.HashData(_key, content)));
        }

        private string GetMessageId(string hash)
        {
            byte[] id = SHA256.HashData(Encoding.ASCII.GetBytes($"{_storageId}:{hash}"));
            return Convert.ToHexString(id, 0, 12).ToLowerInvariant();
        }
    }
}
