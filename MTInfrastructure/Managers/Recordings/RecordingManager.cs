using Microsoft.Extensions.Logging;
using MTCore.Entities.App;
using MTCore.Entities.Helpers;
using MTCore.Entities.Phone.Call;
using MTCore.Entities.PhoneNumber;
using MTCore.Interfaces.Modem;
using MTCore.Models.App;
using MTCore.Models.Phone.Call;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Audio;
using MTInfrastructure.Managers.Live;
using MTInfrastructure.Plans;
using MTInfrastructure.Repositories.Phone;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Managers.Recordings
{
    public record RecordingFile(Stream Content, string DownloadName);

    public class RecordingManager
    {
        public const string ContentType = "audio/wav";
        private const long LowDiskBytes = 1024L * 1024 * 1024;
        private const long FullDiskBytes = 100L * 1024 * 1024;
        private const int MaxChecksWithoutAnnouncement = 20;
        private static readonly TimeSpan CallCheckInterval = TimeSpan.FromMilliseconds(500);

        private readonly IRecordingStore _store;
        private readonly RecordingStorage _storage;
        private readonly CallAudioManager _callAudioManager;
        private readonly RecordingAnnouncer _announcer;
        private readonly LiveEventsManager _liveEventsManager;
        private readonly ILogger<RecordingManager> _logger;
        private readonly ConcurrentDictionary<string, Announcement> _announcements = new ConcurrentDictionary<string, Announcement>();
        private bool _isDiskLowNotified;

        public RecordingManager(
            IRecordingStore store,
            RecordingStorage storage,
            CallAudioManager callAudioManager,
            RecordingAnnouncer announcer,
            LiveEventsManager liveEventsManager,
            ILogger<RecordingManager> logger)
        {
            _store = store;
            _storage = storage;
            _callAudioManager = callAudioManager;
            _announcer = announcer;
            _liveEventsManager = liveEventsManager;
            _logger = logger;
        }

        public required Func<Task<List<PhoneNumberData>>> GetNumbers { get; init; }
        public required Func<Task<AppSettingsData>> GetSettings { get; init; }
        public required Func<string, Task<CallSessionData?>> LoadCall { get; init; }
        public required Func<string, string, Task> AddCallLog { get; init; }
        public required Func<string, string, string, PhoneNumberData?, Task> Notify { get; init; }

        public event Action<RecordingData>? OnChanged;

        public static bool IsRecorded(PhoneNumberData number, CallDirectionEnum direction)
        {
            return direction == CallDirectionEnum.Inbound ? number.Recording.Incoming : number.Recording.Outgoing;
        }

        public void PrepareCall(CallSessionData call, PhoneNumberData number, IModemManager? modemManager)
        {
            call.Recording = IsRecorded(number, call.Direction) ? number.Recording : null;
            if (modemManager != null && call.Recording?.Announcement.IsEnabled == true) _announcer.Prepare(modemManager, call.Recording.Announcement);
        }

        public async Task RecordCall(CallSessionData call, IModemManager? modemManager)
        {
            if (call.Recording == null) return;

            var tap = _callAudioManager.GetTap(call.Id);
            if (!call.Recording.Announcement.IsEnabled)
            {
                await WriteRecording(call, tap, 0);
                return;
            }

            var announcement = _announcements.GetOrAdd(call.Id, _ => new Announcement());
            announcement.IsStarted = true;
            try
            {
                bool isSpoken;
                try
                {
                    isSpoken = await Announce(call, tap, modemManager);
                }
                finally
                {
                    announcement.Finished.TrySetResult();
                }

                if (isSpoken) await WriteRecording(call, tap, tap!.Now);
                if (tap != null) await tap.Completion;
            }
            finally
            {
                _announcements.TryRemove(call.Id, out _);
            }
        }

        public async Task<bool> WaitForAnnouncement(CallSessionData call)
        {
            if (call.Recording?.Announcement.IsEnabled != true) return true;

            var announcement = _announcements.GetOrAdd(call.Id, _ => new Announcement());
            int checksWithoutAnnouncement = 0;
            while (true)
            {
                await Task.WhenAny(announcement.Finished.Task, _announcer.Delay(CallCheckInterval));

                var current = await LoadCall(call.Id);
                if (current == null || !CallSessionRepository.ActiveStatuses.Contains(current.Status))
                {
                    _announcements.TryRemove(call.Id, out _);
                    return false;
                }
                if (announcement.Finished.Task.IsCompleted) return true;
                if (current.Status != CallStatusEnum.CallInProgress || announcement.IsStarted) continue;
                if (++checksWithoutAnnouncement >= MaxChecksWithoutAnnouncement) return true;
            }
        }

        private async Task<bool> Announce(CallSessionData call, CallAudioTap? tap, IModemManager? modemManager)
        {
            var number = await GetNumber(call.PhoneNumberId);
            if (call.Direction == CallDirectionEnum.Outbound && number != null
                && PlanDestination.IsEmergencyNumber(call.To, PlanDestination.GetHomeCountry(number.CountryCode)))
            {
                await TryAddCallLog(call.Id, "Not recorded: the announcement is not spoken in emergency calls");
                return false;
            }

            string? problem = tap == null || modemManager == null
                ? RecordingAnnouncer.CallEnded
                : await _announcer.SpeakAsync(modemManager, call.Recording!.Announcement, tap.Completion);
            if (problem == null)
            {
                await TryAddCallLog(call.Id, "Recording announcement spoken");
                return true;
            }

            await TryAddCallLog(call.Id, $"Not recorded: the recording announcement was not spoken, {problem}");
            if (problem != RecordingAnnouncer.CallEnded)
            {
                await Notify("recording.failed", "Call not recorded", $"{number?.FriendlyName ?? "A number"}: the recording announcement was not spoken, {problem}. The call itself went on.", number);
            }
            return false;
        }

        private async Task<PhoneNumberData?> GetNumber(string phoneNumberId)
        {
            return (await GetNumbers()).FirstOrDefault(n => n.Id == phoneNumberId);
        }

        private async Task WriteRecording(CallSessionData call, CallAudioTap? tap, long startPosition)
        {
            var recorder = new CallRecorder(startPosition);
            if (tap == null || !tap.TryAddSink(recorder))
            {
                await TryAddCallLog(call.Id, "Not recorded: the call ended before the recording could start");
                return;
            }

            try
            {
                var recording = new RecordingData
                {
                    CallId = call.Id,
                    PhoneNumberId = call.PhoneNumberId,
                    ModemIMEI = call.ModemIMEI,
                    Direction = call.Direction,
                    RemoteNumber = call.Direction == CallDirectionEnum.Inbound ? call.From : call.To,
                    SampleRate = tap.SampleRate
                };
                await _store.Insert(recording);
                await PublishChange(recording);
                await TryAddCallLog(call.Id, "Recording started");

                string? problem = await WriteFile(recording, recorder);
                await Finish(recording, problem, await GetNumber(call.PhoneNumberId));
            }
            finally
            {
                tap.RemoveSink(recorder);
            }
        }

        private async Task<string?> WriteFile(RecordingData recording, CallRecorder recorder)
        {
            if (!HasSpace()) return RecordingProblems.DiskFull;

            StereoWavFile? file = null;
            try
            {
                file = _storage.Create(recording.Id, recording.SampleRate);
                return await recorder.RunAsync(file, recording.SampleRate, HasSpace);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, $"Call {recording.CallId}: the recording could not be written.");
                return RecordingProblems.GetWriteProblem(ex);
            }
            finally
            {
                try
                {
                    file?.Dispose();
                }
                catch (IOException ex)
                {
                    _logger.LogWarning($"Call {recording.CallId}: the recording could not be closed cleanly: {ex.Message}");
                }
            }
        }

        private async Task Finish(RecordingData recording, string? problem, PhoneNumberData? number)
        {
            long samples = RepairFile(recording);
            recording.Status = samples > 0 ? RecordingStatusEnum.Ready : RecordingStatusEnum.Failed;
            recording.IsComplete = samples > 0 && problem == null;
            recording.Message = problem ?? (samples > 0 ? null : RecordingProblems.NoSound);
            recording.DurationSeconds = (int)Math.Round((double)samples / recording.SampleRate);
            recording.SizeBytes = samples > 0 ? StereoWavFile.HeaderBytes + samples * StereoWavFile.BytesPerSample : 0;
            recording.EndedAt = problem == RecordingProblems.AppStopped ? recording.StartedAt.AddSeconds(recording.DurationSeconds) : DateTime.UtcNow;
            if (samples == 0) TryDeleteFile(recording.Id);

            await _store.Update(recording);
            await PublishChange(recording);
            await TryAddCallLog(recording.CallId, GetEndLog(recording));

            if (problem == RecordingProblems.DiskFull) await CheckDisk();
            else if (problem is not null and not RecordingProblems.AppStopped)
            {
                await Notify("recording.failed", "Call recording failed", $"{number?.FriendlyName ?? "A number"}: {problem}. The call itself went on.", number);
            }
        }

        private static string GetEndLog(RecordingData recording)
        {
            if (recording.Status == RecordingStatusEnum.Failed) return $"Not recorded: {recording.Message}";
            return recording.IsComplete ? "Recording saved" : $"Recording saved, but it is not complete: {recording.Message}";
        }

        public async Task RepairOpenRecordings()
        {
            foreach (var recording in await _store.GetOpen())
            {
                await Finish(recording, RecordingProblems.AppStopped, null);
            }
        }

        public async Task CheckDisk()
        {
            if (!(await GetNumbers()).Any(n => n.Recording.Incoming || n.Recording.Outgoing)) return;

            if (!IsDiskLow(_storage.GetFreeBytes()))
            {
                _isDiskLowNotified = false;
                return;
            }
            if (_isDiskLowNotified) return;

            _isDiskLowNotified = true;
            await Notify("recording.disk_low", "Little space for recordings", "The disk for call recordings is almost full. Calls go on, but they are not recorded when it is full.", null);
        }

        public async Task DeleteOldRecordings()
        {
            int? days = (await GetSettings()).RecordingRetentionDays;
            if (days is not > 0) return;

            foreach (var recording in await _store.GetEndedBefore(DateTime.UtcNow.AddDays(-days.Value)))
            {
                await TryDelete(recording);
            }
        }

        public async Task<FunctionReturnResult<RecordingListModel>> GetRecordings(RecordingListRequestModel request, IReadOnlyCollection<string>? allowedNumberIds = null)
        {
            var result = new FunctionReturnResult<RecordingListModel>();
            if (!HistoryFilters.IsValidPaging(request.Page, request.PageSize))
            {
                result.Code = "GetRecordings:INVALID_PAGING";
                result.Message = HistoryFilters.InvalidPagingMessage;
                return result;
            }
            if (!HistoryFilters.TryParseDates(request.From, request.To, out var from, out var to))
            {
                result.Code = "GetRecordings:INVALID_DATES";
                result.Message = HistoryFilters.InvalidDatesMessage;
                return result;
            }
            if (!HistoryFilters.TryParseEnum<CallDirectionEnum>(request.Direction, out var direction))
            {
                result.Code = "GetRecordings:INVALID_DIRECTION";
                result.Message = "Direction must be Inbound or Outbound";
                return result;
            }

            try
            {
                var filter = new RecordingFilter
                {
                    AllowedNumberIds = allowedNumberIds,
                    PhoneNumberId = request.PhoneNumberId,
                    ModemIMEI = request.ModemIMEI,
                    CallId = request.CallId,
                    Direction = direction,
                    SearchPattern = HistoryFilters.GetSearchPattern(request.Search),
                    From = from,
                    To = to
                };
                var recordings = await _store.GetPage(filter, request.Page, request.PageSize);
                var totals = await _store.GetTotals(filter);

                result.Success = true;
                result.Data = new RecordingListModel
                {
                    Items = await MapRecordings(recordings),
                    Total = totals.Count,
                    Page = request.Page,
                    PageSize = request.PageSize,
                    Totals = totals
                };
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading recordings");
                result.Code = "GetRecordings:FAILED";
                result.Message = "Could not read the recordings";
                return result;
            }
        }

        public async Task<FunctionReturnResult<RecordingModel>> GetRecording(string id)
        {
            var result = new FunctionReturnResult<RecordingModel>();
            var recording = await _store.Get(id);
            if (recording == null)
            {
                result.Code = "GetRecording:NOT_FOUND";
                result.Message = "Recording not found";
                return result;
            }

            result.Success = true;
            result.Data = (await MapRecordings(new List<RecordingData> { recording })).Single();
            CheckFile(result.Data);
            return result;
        }

        public void CheckFile(CallRecordingModel recording)
        {
            recording.IsFileMissing = recording.Status == RecordingStatusEnum.Ready.ToString() && !_storage.HasFile(recording.Id);
        }

        public async Task<FunctionReturnResult<RecordingFile>> OpenFile(string id)
        {
            var result = new FunctionReturnResult<RecordingFile>();
            var recording = await _store.Get(id);
            if (recording == null || recording.Status == RecordingStatusEnum.Deleted)
            {
                result.Code = "GetRecordingFile:NOT_FOUND";
                result.Message = "Recording not found";
                return result;
            }
            if (recording.Status == RecordingStatusEnum.Recording)
            {
                result.Code = "GetRecordingFile:NOT_READY";
                result.Message = "The call is still being recorded";
                return result;
            }

            var content = recording.Status == RecordingStatusEnum.Ready ? _storage.OpenRead(recording.Id) : null;
            if (content == null)
            {
                result.Code = "GetRecordingFile:FILE_MISSING";
                result.Message = "There is no file for this recording";
                return result;
            }

            result.Success = true;
            result.Data = new RecordingFile(content, GetDownloadName(recording));
            return result;
        }

        public async Task<FunctionReturnResult> DeleteRecording(string id)
        {
            var result = new FunctionReturnResult();
            var recording = await _store.Get(id);
            if (recording == null || recording.Status == RecordingStatusEnum.Deleted)
            {
                result.Code = "DeleteRecording:NOT_FOUND";
                result.Message = "Recording not found";
                return result;
            }
            if (recording.Status == RecordingStatusEnum.Recording)
            {
                result.Code = "DeleteRecording:IN_PROGRESS";
                result.Message = "The call is still being recorded. Delete it after the call";
                return result;
            }
            if (!await TryDelete(recording))
            {
                result.Code = "DeleteRecording:FAILED";
                result.Message = "The file could not be deleted";
                return result;
            }

            result.Success = true;
            return result;
        }

        public async Task<RecordingUsageModel> GetUsage()
        {
            var totals = await _store.GetTotals(new RecordingFilter());
            long? freeBytes = _storage.GetFreeBytes();
            return new RecordingUsageModel { Count = totals.Count, SizeBytes = totals.SizeBytes, FreeBytes = freeBytes, IsDiskLow = IsDiskLow(freeBytes) };
        }

        public async Task<List<OverviewWarningModel>> GetWarnings()
        {
            var warnings = new List<OverviewWarningModel>();
            if (!(await GetNumbers()).Any(n => n.Recording.Incoming || n.Recording.Outgoing)) return warnings;

            if (!_storage.IsUsable())
            {
                warnings.Add(new OverviewWarningModel { Code = "recording.unavailable", Severity = "critical", Message = "The folder for call recordings cannot be used, so calls are not recorded" });
            }
            else if (IsDiskLow(_storage.GetFreeBytes()))
            {
                warnings.Add(new OverviewWarningModel { Code = "recording.disk_low", Severity = "warning", Message = "The disk for call recordings is almost full" });
            }
            return warnings;
        }

        public async Task<Dictionary<string, CallRecordingModel>> GetByCalls(IReadOnlyCollection<string> callIds)
        {
            int? days = (await GetSettings()).RecordingRetentionDays;
            return (await _store.GetByCalls(callIds))
                .GroupBy(r => r.CallId)
                .ToDictionary(g => g.Key, g => MapSummary(new CallRecordingModel(), g.OrderByDescending(r => r.StartedAt).First(), days));
        }

        public static string GetDownloadName(RecordingData recording)
        {
            string direction = recording.Direction == CallDirectionEnum.Inbound ? "in" : "out";
            string number = Regex.Replace(recording.RemoteNumber, "[^A-Za-z0-9+]", string.Empty);
            return $"call {recording.StartedAt:yyyy-MM-dd HH-mm-ss} {direction} {number}".TrimEnd() + ".wav";
        }

        private class Announcement
        {
            private volatile bool _isStarted;

            public bool IsStarted { get => _isStarted; set => _isStarted = value; }
            public TaskCompletionSource Finished { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private bool HasSpace() => _storage.GetFreeBytes() is not < FullDiskBytes;

        private static bool IsDiskLow(long? freeBytes) => freeBytes < LowDiskBytes;

        private long RepairFile(RecordingData recording)
        {
            try
            {
                return _storage.Repair(recording.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, $"Call {recording.CallId}: the recording could not be read.");
                return 0;
            }
        }

        private async Task<bool> TryDelete(RecordingData recording)
        {
            if (!TryDeleteFile(recording.Id)) return false;

            recording.Status = RecordingStatusEnum.Deleted;
            recording.DeletedAt = DateTime.UtcNow;
            await _store.Update(recording);
            await PublishChange(recording);
            return true;
        }

        private bool TryDeleteFile(string recordingId)
        {
            try
            {
                _storage.Delete(recordingId);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, $"Recording {recordingId} could not be deleted.");
                return false;
            }
        }

        private async Task TryAddCallLog(string callId, string text)
        {
            try
            {
                await AddCallLog(callId, text);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Call {callId}: could not write to the call log.");
            }
        }

        private async Task PublishChange(RecordingData recording)
        {
            OnChanged?.Invoke(recording);
            if (!_liveEventsManager.HasConnections) return;
            _liveEventsManager.Publish("recording.updated", (await MapRecordings(new List<RecordingData> { recording })).Single());
        }

        private async Task<List<RecordingModel>> MapRecordings(List<RecordingData> recordings)
        {
            int? days = (await GetSettings()).RecordingRetentionDays;
            var names = (await GetNumbers()).ToDictionary(n => n.Id, n => n.FriendlyName);
            return recordings.Select(r => MapSummary(new RecordingModel
            {
                CallId = r.CallId,
                PhoneNumberId = r.PhoneNumberId,
                PhoneNumberName = names.GetValueOrDefault(r.PhoneNumberId),
                ModemIMEI = r.ModemIMEI,
                Direction = r.Direction.ToString(),
                RemoteNumber = r.RemoteNumber,
                Message = r.Message,
                StartedAt = r.StartedAt,
                EndedAt = r.EndedAt,
                SampleRate = r.SampleRate,
                DeletedAt = r.DeletedAt
            }, r, days)).ToList();
        }

        private static TModel MapSummary<TModel>(TModel model, RecordingData recording, int? retentionDays) where TModel : CallRecordingModel
        {
            bool isKept = retentionDays is not > 0 || recording.EndedAt == null || recording.Status == RecordingStatusEnum.Deleted;
            model.Id = recording.Id;
            model.Status = recording.Status.ToString();
            model.IsComplete = recording.IsComplete;
            model.DurationSeconds = recording.DurationSeconds;
            model.SizeBytes = recording.SizeBytes;
            model.DeletesAt = isKept ? null : recording.EndedAt!.Value.AddDays(retentionDays!.Value);
            return model;
        }
    }
}
