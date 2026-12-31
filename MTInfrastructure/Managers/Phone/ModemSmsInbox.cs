using Microsoft.Extensions.Logging;
using MTCore.Entities.Enums;
using MTCore.Entities.Modem.Log;
using MTCore.Entities.Phone.Message;
using MTCore.Interfaces.Modem;
using MTCore.Models.Modem;
using MTInfrastructure.Helpers;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Managers.Phone
{
    public class ModemSmsInbox : ISmsStorage
    {
        private const string SimStorage = "SM";
        private const string ModemStorage = "ME";
        private const string Direct = "AT+CNMI=1,2,0,0,0";
        private const string StoreFirst = "AT+CNMI=2,1,0,0,0";
        private const int EnoughFreePlaces = 20;
        private const int FailuresUntilDirect = 2;
        private const int MaxUnansweredLists = 2;
        private const string ListsOff = "The modem did not answer when its stored SMS were listed, twice. ModemTel does not list them again until the modem starts anew, and SMS are taken directly.";
        private const string NotAccepted = "The SMS that are already stored could not be listed for certain, so nothing is stored or deleted there and SMS are taken directly. ModemTel tries again every minute.";

        private readonly ICommandProcessor _processor;
        private readonly IModemManager _modem;
        private readonly ISmsInboxStore _store;
        private readonly Func<string, string, Task<SmsSaveResultEnum>> _saveSms;
        private readonly byte[] _key;
        private readonly ILogger _logger;
        private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);

        private readonly ConcurrentDictionary<string, SmsFirstLists> _firstLists = new ConcurrentDictionary<string, SmsFirstLists>();

        private SmsInbox? _inbox;
        private string? _lastCardHash;
        private string? _storage;
        private string? _cardHash;
        private int _cardFailures;
        private bool _isRefusalLogged;
        private bool _isListProblemLogged;
        private (string Read, string Write, string Receive)? _storagesBefore;
        private DateTime _nextStart = DateTime.MinValue;
        private DateTime _lastCheck = DateTime.MinValue;
        private volatile bool _isAnswering = true;
        private bool _isReturnPending;
        private int _unansweredLists;
        private int? _unexplainedUsed;

        public ModemSmsInbox(ICommandProcessor processor, IModemManager modem, ISmsInboxStore store, Func<string, string, Task<SmsSaveResultEnum>> saveSms, byte[] key, ILogger logger)
        {
            _key = key;
            _processor = processor;
            _modem = modem;
            _store = store;
            _saveSms = saveSms;
            _logger = logger;
            _processor.OnSmsStored += (storage, index) => _ = HandleNotice(storage, index);
        }

        public TimeSpan ScanAgain { get; init; } = TimeSpan.FromSeconds(15);
        public TimeSpan ScanInterval { get; init; } = TimeSpan.FromMinutes(5);
        public TimeSpan StartAgain { get; init; } = TimeSpan.FromMinutes(1);
        public uint ListTimeoutMs { get; init; } = 15000;
        public Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;
        public Func<Task> PauseBetweenLists { get; init; } = () => Task.Delay(TimeSpan.FromSeconds(10));
        public Func<Task<bool>> HasNumber { get; init; } = () => Task.FromResult(true);
        public SmsStorageModel? Usage { get; private set; }
        private bool AreListsOff => _unansweredLists >= MaxUnansweredLists;
        private bool IsModemInUse => _modem.IsInCall || _modem.RingingIncomingCall != null;

        public async Task Check()
        {
            if (!await _lock.WaitAsync(0)) return;
            try
            {
                if (AreListsOff && !_isReturnPending) return;

                string? cardHash = await ReadCardHash();
                if (_isReturnPending) await ReturnToDirect();
                if (cardHash == null)
                {
                    if (_isAnswering && ++_cardFailures >= FailuresUntilDirect && _inbox != null) await StopStoring("The SIM card cannot be read, so SMS are taken directly from the modem again.");
                    return;
                }

                _cardFailures = 0;
                if (_lastCardHash != null && _lastCardHash != cardHash) _firstLists.Clear();
                _lastCardHash = cardHash;
                if (_inbox != null && _cardHash != cardHash) await StopStoring("The SIM card was changed.");
                if (AreListsOff || _isReturnPending) return;
                if (_inbox == null && !await StartStoring(cardHash)) return;
                await CheckInbox(_inbox!);
            }
            catch (Exception ex)
            {
                _logger.LogError($"The SMS storage of a modem could not be checked ({ex.GetType().Name}).");
            }
            finally
            {
                _lock.Release();
            }
        }

        private async Task CheckInbox(SmsInbox inbox)
        {
            if (IsModemInUse || DateTime.UtcNow - _lastCheck < (inbox.HasWork ? ScanAgain : ScanInterval)) return;
            _lastCheck = DateTime.UtcNow;

            if (await ReadPlaces() is not { } places) return;
            if (!inbox.IsListNeeded && places.Used != inbox.ExpectedUsed)
            {
                await inbox.HandleOpen(false);
                if (await ReadPlaces() is not { } settled) return;
                places = settled;
            }
            if (!inbox.IsListNeeded && places.Used == inbox.ExpectedUsed)
            {
                _unexplainedUsed = null;
                if (inbox.HasWork) await inbox.HandleOpen(inbox.WaitingCount > 0 && await HasNumber());
                Usage = await ReadPlaces() ?? places;
                return;
            }

            bool isListed = await inbox.Scan();
            if (AreListsOff)
            {
                await StopStoring(ListsOff);
                return;
            }
            if (await ReadPlaces() is not { } after) return;

            Usage = after;
            if (!isListed || after.Used == inbox.ExpectedUsed) return;
            if (_unexplainedUsed == after.Used) inbox.AcceptUsed(after.Used);
            _unexplainedUsed = after.Used;
        }

        public async Task<StoredSmsList?> List()
        {
            if (IsModemInUse) return null;
            var (isRead, answer) = await Send("AT+CMGL=4", ListTimeoutMs);
            if (!isRead)
            {
                if (!_isAnswering) _unansweredLists++;
                return null;
            }

            var lines = WithoutEnd(answer);
            var stored = new List<StoredSms>();
            bool isReadable = true;
            for (int i = 0; i < lines.Count; i++)
            {
                var header = Regex.Match(lines[i], @"^\+CMGL:\s*(\d+)\s*,\s*([0-3])\s*,(?:""[^""]*""|[^,]*),\s*(\d+)$");
                string? hex = header.Success ? ReadHex(lines, i + 1, int.Parse(header.Groups[3].Value)) : null;
                if (hex == null)
                {
                    isReadable = false;
                    continue;
                }
                stored.Add(new StoredSms(int.Parse(header.Groups[1].Value), hex, IsReceived(header.Groups[2].Value)));
                i++;
            }
            return new StoredSmsList(stored, isReadable, (await ReadPlaces())?.Used);
        }

        public async Task<SmsReadResult> Read(int index)
        {
            var (isRead, answer) = await Send($"AT+CMGR={index}", 5000);
            var lines = WithoutEnd(answer);
            if (!isRead) return new SmsReadResult(lines.Any(l => Regex.IsMatch(l, @"\+CMS ERROR:\s*(321\b|invalid memory index)", RegexOptions.IgnoreCase)), null);
            if (lines.Count == 0) return new SmsReadResult(true, null);

            var header = Regex.Match(lines[0], @"^\+CMGR:\s*([0-3])\s*,(?:""[^""]*""|[^,]*),\s*(\d+)$");
            string? hex = header.Success && lines.Count == 2 ? ReadHex(lines, 1, int.Parse(header.Groups[2].Value)) : null;
            return hex == null ? new SmsReadResult(false, null) : new SmsReadResult(true, new StoredSms(index, hex, IsReceived(header.Groups[1].Value)));
        }

        private static List<string> WithoutEnd(List<string> answer)
        {
            return answer.Select(l => l.Trim()).Where(l => l.Length > 0 && l != "OK").ToList();
        }

        private static bool IsReceived(string status) => status is "0" or "1";

        private static string? ReadHex(List<string> lines, int line, int length)
        {
            if (line >= lines.Count || !Regex.IsMatch(lines[line], "^([0-9A-Fa-f]{2})+$")) return null;
            int serviceCenterLength = Convert.ToInt32(lines[line].Substring(0, 2), 16);
            return lines[line].Length / 2 == 1 + serviceCenterLength + length ? lines[line] : null;
        }

        public async Task<bool> Delete(int index) => (await Send($"AT+CMGD={index}", 5000)).IsAccepted;

        private async Task HandleNotice(string storage, int index)
        {
            var inbox = _inbox;
            if (inbox == null)
            {
                GetFirstLists(storage).Reported.TryAdd(index, true);
                return;
            }
            if (storage == _storage) await inbox.HandleNotice(index);
            else await _modem.LogEvent(ModemLogTypeEnum.Warning, $"An SMS was stored in {storage}, but ModemTel uses {_storage}. It was not read.");
        }

        private SmsFirstLists GetFirstLists(string storage) => _firstLists.GetOrAdd(storage, _ => new SmsFirstLists());

        private async Task<bool> StartStoring(string cardHash)
        {
            if (IsModemInUse || DateTime.UtcNow < _nextStart) return false;
            _nextStart = DateTime.UtcNow + StartAgain;

            await Send(Direct, 2000);
            var usage = await SelectStorage(cardHash);
            _storage = usage?.Storage;
            var inbox = usage == null ? null : new SmsInbox(GetStorageId(usage.Storage, cardHash), this, _store, _saveSms, _logger, cardHash, _key) { Clock = Clock, PauseBetweenLists = PauseBetweenLists, FirstLists = GetFirstLists(usage.Storage) };
            if (usage == null || !await inbox!.Start())
            {
                bool isInUse = IsModemInUse;
                await StopStoring(AreListsOff ? ListsOff : _isListProblemLogged || isInUse ? null : NotAccepted);
                if (!isInUse) _isListProblemLogged = true;
                _nextStart = DateTime.UtcNow + StartAgain;
                return false;
            }
            _isListProblemLogged = false;

            _cardHash = cardHash;
            _inbox = inbox;
            usage.OldCount = inbox.OldCount;
            Usage = usage;
            if (!(await Send(StoreFirst, 2000)).IsAccepted)
            {
                await StopStoring(_isRefusalLogged ? null : "The modem refused to store SMS first, so they are taken directly.");
                _isRefusalLogged = true;
                _nextStart = DateTime.UtcNow + StartAgain;
                return false;
            }
            _isRefusalLogged = false;

            _lastCheck = DateTime.MinValue;
            _unexplainedUsed = null;
            await _modem.LogEvent(ModemLogTypeEnum.Information, $"SMS are stored in {_storage} first and deleted there after ModemTel has saved them. {usage.Used} of {usage.Total} places are in use, {inbox.OldCount} by older SMS that stay untouched. The modem used {_storagesBefore!.Value.Receive} before.");
            return true;
        }

        private async Task StopStoring(string? reason)
        {
            _inbox = null;
            _storage = null;
            _cardHash = null;
            Usage = null;
            _nextStart = DateTime.MinValue;
            _isReturnPending = true;
            await ReturnToDirect();
            if (reason != null) await _modem.LogEvent(ModemLogTypeEnum.Warning, reason);
        }

        private async Task ReturnToDirect()
        {
            if (!_isAnswering) return;
            await Send(Direct, 2000);
            if (_storagesBefore is { } before) await Send($"AT+CPMS=\"{before.Read}\",\"{before.Write}\",\"{before.Receive}\"", 5000);
            _isReturnPending = !_isAnswering;
        }

        private string GetStorageId(string storage, string cardHash) => storage == SimStorage ? $"{SimStorage}:{cardHash}" : $"{ModemStorage}:{_modem.IMEI}";

        private async Task<bool> IsKnown(string storage, string cardHash) => (await _store.Get(GetStorageId(storage, cardHash)))?.CardHash == cardHash;

        private async Task<SmsStorageModel?> SelectStorage(string cardHash)
        {
            string? known = await IsKnown(SimStorage, cardHash) ? SimStorage : await IsKnown(ModemStorage, cardHash) ? ModemStorage : null;
            string beforeId = $"Before:{_modem.IMEI}";
            if (_storagesBefore == null && (await _store.Get(beforeId))?.StoragesBefore is { Count: 3 } saved) _storagesBefore = (saved[0], saved[1], saved[2]);
            if (_storagesBefore == null)
            {
                var (_, lines) = await Send("AT+CPMS?", 5000);
                var storages = Regex.Match(string.Join("\n", lines), @"\+CPMS:\s*""([A-Z]+)""\s*,\s*\d+\s*,\s*\d+\s*,\s*""([A-Z]+)""\s*,\s*\d+\s*,\s*\d+\s*,\s*""([A-Z]+)""");
                if (!storages.Success) return null;
                var before = storages.Groups.Values.Skip(1).Select(g => g.Value).ToList();
                await _store.Save(new SmsInboxData { StorageId = beforeId, StoragesBefore = before });
                _storagesBefore = (before[0], before[1], before[2]);
            }
            if (known != null) return await Select(known);

            var sim = await Select(SimStorage);
            if (sim != null && sim.Total - sim.Used >= EnoughFreePlaces) return sim;

            var modem = await Select(ModemStorage);
            if (sim == null || (modem != null && modem.Total - modem.Used > sim.Total - sim.Used)) return modem;
            return await Select(SimStorage);
        }

        private async Task<SmsStorageModel?> Select(string storage)
        {
            var (isAccepted, lines) = await Send($"AT+CPMS=\"{storage}\",\"{_storagesBefore!.Value.Write}\",\"{storage}\"", 5000);
            var places = Regex.Match(string.Join("\n", lines), @"\+CPMS:\s*(\d+)\s*,\s*(\d+)");
            if (!isAccepted || !places.Success) return null;
            return Describe(storage, int.Parse(places.Groups[1].Value), int.Parse(places.Groups[2].Value));
        }

        private async Task<SmsStorageModel?> ReadPlaces()
        {
            var (_, lines) = await Send("AT+CPMS?", 5000);
            var places = Regex.Match(string.Join("\n", lines), @"\+CPMS:\s*""([A-Z]+)""\s*,\s*(\d+)\s*,\s*(\d+)");
            if (!places.Success || places.Groups[1].Value != _storage) return null;
            return Describe(_storage, int.Parse(places.Groups[2].Value), int.Parse(places.Groups[3].Value));
        }

        private SmsStorageModel Describe(string storage, int used, int total)
        {
            return new SmsStorageModel { Storage = storage, Used = used, Total = total, OldCount = _inbox?.OldCount ?? 0, WaitingCount = _inbox?.WaitingCount ?? 0, Level = SmsInbox.GetLevel(used, total).ToString() };
        }

        public async Task<string?> ReadCardHash()
        {
            string? id = await ReadCardId();
            return id == null ? null : Convert.ToHexString(HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(id)));
        }

        private async Task<string?> ReadCardId()
        {
            var (_, lines) = await Send(_modem.ModemType == ModemTypeEnum.QuectelEG25 ? "AT+QCCID" : "AT+CICCID", 2000);
            string? id = SimCardReply.ReadCardId(lines);
            return id ?? SimCardReply.ReadCardId((await Send("AT+CRSM=176,12258,0,0,10", 2000)).Lines);
        }

        private async Task<(bool IsAccepted, List<string> Lines)> Send(string text, uint timeout)
        {
            bool changesStorage = text.StartsWith("AT+CPMS=");
            if (changesStorage && !_isAnswering) return (false, new List<string>());

            var command = _processor.CreateCommand(text, timeout: timeout, isMultiLine: true, disableLogging: true);
            command.IsSentOnce = true;
            command.IsPrivate = true;
            var (isAccepted, lines) = await _processor.SendBackgroundCommandAsync(command);
            _isAnswering = isAccepted || lines.Any(l => Regex.IsMatch(l.Trim(), @"^(ERROR$|\+CM[ES] ERROR)"));
            return (isAccepted, lines);
        }
    }
}
