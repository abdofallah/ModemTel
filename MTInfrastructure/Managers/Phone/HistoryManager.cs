using Microsoft.Extensions.Logging;
using MTCore.Entities.Helpers;
using MTCore.Entities.Phone.Call;
using MTCore.Entities.Phone.Message;
using MTCore.Models.Phone.Call;
using MTCore.Models.Phone.Message;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Live;
using MTInfrastructure.Managers.Recordings;
using MTInfrastructure.Repositories.Modem;
using MTInfrastructure.Repositories.Phone;

namespace MTInfrastructure.Managers.Phone
{
    public class HistoryManager
    {
        private readonly CallSessionRepository _callSessionRepository;
        private readonly MessageRepository _messageRepository;
        private readonly PhoneNumberRepository _phoneNumberRepository;
        private readonly ModemRepository _modemRepository;
        private readonly LiveEventsManager _liveEventsManager;
        private readonly RecordingManager _recordingManager;
        private readonly ILogger<HistoryManager> _logger;
        private readonly SemaphoreSlim _publishLock = new SemaphoreSlim(1, 1);

        public HistoryManager(
            CallSessionRepository callSessionRepository,
            MessageRepository messageRepository,
            PhoneNumberRepository phoneNumberRepository,
            ModemRepository modemRepository,
            LiveEventsManager liveEventsManager,
            RecordingManager recordingManager,
            ILogger<HistoryManager> logger)
        {
            _callSessionRepository = callSessionRepository;
            _messageRepository = messageRepository;
            _phoneNumberRepository = phoneNumberRepository;
            _modemRepository = modemRepository;
            _liveEventsManager = liveEventsManager;
            _recordingManager = recordingManager;
            _logger = logger;

            _callSessionRepository.OnChanged += id => PublishCall(id).FireAndForget(_logger);
            _recordingManager.OnChanged += recording => PublishCall(recording.CallId).FireAndForget(_logger);
            _messageRepository.OnChanged += id => PublishMessage(id).FireAndForget(_logger);
        }

        public async Task<FunctionReturnResult<CallHistoryResultModel>> GetCallHistory(CallHistoryRequestModel request)
        {
            var result = new FunctionReturnResult<CallHistoryResultModel>();

            if (!HistoryFilters.IsValidPaging(request.Page, request.PageSize))
            {
                result.Code = "GetCallHistory:INVALID_PAGING";
                result.Message = HistoryFilters.InvalidPagingMessage;
                return result;
            }
            if (!HistoryFilters.TryParseDates(request.From, request.To, out var from, out var to))
            {
                result.Code = "GetCallHistory:INVALID_DATES";
                result.Message = HistoryFilters.InvalidDatesMessage;
                return result;
            }
            if (!HistoryFilters.TryParseEnum<CallDirectionEnum>(request.Direction, out var direction))
            {
                result.Code = "GetCallHistory:INVALID_DIRECTION";
                result.Message = "Direction must be Inbound or Outbound";
                return result;
            }
            if (!HistoryFilters.TryParseEnums<CallStatusEnum>(request.Status, out var statuses))
            {
                result.Code = "GetCallHistory:INVALID_STATUS";
                result.Message = "Unknown call status";
                return result;
            }

            try
            {
                var (calls, groups) = await _callSessionRepository.GetCallHistory(
                    request.PhoneNumberId, request.ModemIMEI, direction, statuses, request.Answered,
                    HistoryFilters.GetSearchPattern(request.Search), from, to, request.Page, request.PageSize);
                var names = await GetNames();

                var totals = CountCalls(groups);

                result.Success = true;
                result.Data = new CallHistoryResultModel
                {
                    Items = await AddRecordings(calls.Select(c => MapCall(new CallHistoryItemModel(), c, names)).ToList()),
                    Total = totals.Count,
                    Page = request.Page,
                    PageSize = request.PageSize,
                    Totals = totals
                };
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading call history");
                result.Code = "GetCallHistory:FAILED";
                result.Message = "Could not read the call history";
                return result;
            }
        }

        public static CallHistoryTotalsModel CountCalls(IEnumerable<(CallDirectionEnum direction, CallStatusEnum status, bool answered, long count, long seconds)> groups)
        {
            var totals = new CallHistoryTotalsModel();
            foreach (var group in groups)
            {
                totals.Count += group.count;
                totals.DurationSeconds += group.seconds;
                if (group.direction == CallDirectionEnum.Inbound) totals.Inbound += group.count;
                else totals.Outbound += group.count;
                if (group.answered) totals.Answered += group.count;
                if (group.status == CallStatusEnum.MissedCallIncoming) totals.Missed += group.count;
                if (group.status == CallStatusEnum.Failed) totals.Failed += group.count;
            }
            return totals;
        }

        public async Task<FunctionReturnResult<CallDetailsModel>> GetCallDetails(string id)
        {
            var result = new FunctionReturnResult<CallDetailsModel>();
            try
            {
                var call = await _callSessionRepository.GetCallSessionById(id);
                if (call == null)
                {
                    result.Code = "GetCallDetails:NOT_FOUND";
                    result.Message = "Call not found";
                    return result;
                }

                result.Success = true;
                result.Data = MapCall(new CallDetailsModel { Logs = call.Logs }, call, await GetNames());
                await AddRecordings(new List<CallHistoryItemModel> { result.Data });
                if (result.Data.Recording != null) _recordingManager.CheckFile(result.Data.Recording);
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading call");
                result.Code = "GetCallDetails:FAILED";
                result.Message = "Could not read the call";
                return result;
            }
        }

        public async Task<List<CallHistoryItemModel>> GetActiveCalls()
        {
            var calls = await _callSessionRepository.GetActiveCallSessions();
            var names = await GetNames();
            return await AddRecordings(calls.Select(c => MapCall(new CallHistoryItemModel(), c, names)).ToList());
        }

        public async Task<FunctionReturnResult<MessageHistoryResultModel>> GetMessageHistory(MessageHistoryRequestModel request)
        {
            var result = new FunctionReturnResult<MessageHistoryResultModel>();

            if (!HistoryFilters.IsValidPaging(request.Page, request.PageSize))
            {
                result.Code = "GetMessageHistory:INVALID_PAGING";
                result.Message = HistoryFilters.InvalidPagingMessage;
                return result;
            }
            if (!HistoryFilters.TryParseDates(request.From, request.To, out var from, out var to))
            {
                result.Code = "GetMessageHistory:INVALID_DATES";
                result.Message = HistoryFilters.InvalidDatesMessage;
                return result;
            }
            if (!HistoryFilters.TryParseEnum<MessageDirectionEnum>(request.Direction, out var direction))
            {
                result.Code = "GetMessageHistory:INVALID_DIRECTION";
                result.Message = "Direction must be Inbound or Outbound";
                return result;
            }
            if (!HistoryFilters.TryParseEnums<MessageStatusEnum>(request.Status, out var statuses))
            {
                result.Code = "GetMessageHistory:INVALID_STATUS";
                result.Message = "Unknown message status";
                return result;
            }

            try
            {
                var (messages, groups) = await _messageRepository.GetMessageHistory(
                    request.PhoneNumberId, request.ModemIMEI, direction, statuses,
                    HistoryFilters.GetSearchPattern(request.Search), from, to, request.Page, request.PageSize);
                var names = await GetNames();

                var totals = CountMessages(groups);

                result.Success = true;
                result.Data = new MessageHistoryResultModel
                {
                    Items = messages.Select(m => MapMessage(m, names)).ToList(),
                    Total = totals.Count,
                    Page = request.Page,
                    PageSize = request.PageSize,
                    Totals = totals
                };
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading message history");
                result.Code = "GetMessageHistory:FAILED";
                result.Message = "Could not read the message history";
                return result;
            }
        }

        public static MessageHistoryTotalsModel CountMessages(IEnumerable<(MessageDirectionEnum direction, MessageStatusEnum status, long count)> groups)
        {
            var totals = new MessageHistoryTotalsModel();
            foreach (var group in groups)
            {
                totals.Count += group.count;
                if (group.direction == MessageDirectionEnum.Inbound) totals.Received += group.count;
                else if (group.status == MessageStatusEnum.Sent || group.status == MessageStatusEnum.Delivered) totals.Sent += group.count;
                else if (group.status == MessageStatusEnum.NotConfirmed) totals.NotConfirmed += group.count;
                if (group.status == MessageStatusEnum.Failed) totals.Failed += group.count;
            }
            return totals;
        }

        public async Task<FunctionReturnResult<MessageHistoryItemModel>> GetMessageDetails(string id)
        {
            var result = new FunctionReturnResult<MessageHistoryItemModel>();
            try
            {
                var message = await _messageRepository.GetMessageById(id);
                if (message == null)
                {
                    result.Code = "GetMessageDetails:NOT_FOUND";
                    result.Message = "Message not found";
                    return result;
                }

                result.Success = true;
                result.Data = MapMessage(message, await GetNames());
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading message");
                result.Code = "GetMessageDetails:FAILED";
                result.Message = "Could not read the message";
                return result;
            }
        }

        private async Task PublishCall(string id)
        {
            if (!_liveEventsManager.HasConnections) return;

            await _publishLock.WaitAsync();
            try
            {
                var call = await _callSessionRepository.GetCallSessionById(id);
                if (call == null) return;

                var model = MapCall(new CallHistoryItemModel(), call, await GetNames());
                await AddRecordings(new List<CallHistoryItemModel> { model });
                _liveEventsManager.Publish("call.updated", model);
            }
            finally
            {
                _publishLock.Release();
            }
        }

        private async Task PublishMessage(string id)
        {
            if (!_liveEventsManager.HasConnections) return;

            await _publishLock.WaitAsync();
            try
            {
                var message = await _messageRepository.GetMessageById(id);
                if (message != null) _liveEventsManager.Publish("message.updated", MapMessage(message, await GetNames()));
            }
            finally
            {
                _publishLock.Release();
            }
        }

        private async Task<(Dictionary<string, string> phoneNumbers, Dictionary<string, string> modems)> GetNames()
        {
            var phoneNumbers = await _phoneNumberRepository.GetPhoneNumbers();
            var modems = await _modemRepository.GetModems();
            return (phoneNumbers.ToDictionary(p => p.Id, p => p.FriendlyName), modems.ToDictionary(m => m.IMEI, m => m.FriendlyName));
        }

        private async Task<List<CallHistoryItemModel>> AddRecordings(List<CallHistoryItemModel> calls)
        {
            var recordings = await _recordingManager.GetByCalls(calls.Select(c => c.Id!).ToList());
            foreach (var call in calls) call.Recording = recordings.GetValueOrDefault(call.Id!);
            return calls;
        }

        private static TModel MapCall<TModel>(TModel model, CallSessionData call, (Dictionary<string, string> phoneNumbers, Dictionary<string, string> modems) names) where TModel : CallHistoryItemModel
        {
            model.Id = call.Id;
            model.PhoneNumberId = call.PhoneNumberId;
            model.PhoneNumberName = names.phoneNumbers.GetValueOrDefault(call.PhoneNumberId);
            model.ModemIMEI = call.ModemIMEI;
            model.ModemName = names.modems.GetValueOrDefault(call.ModemIMEI);
            model.From = call.Direction == CallDirectionEnum.Outbound ? PhoneNumberFormatter.NormalizeStored(call.From) : call.From;
            model.To = call.Direction == CallDirectionEnum.Inbound ? PhoneNumberFormatter.NormalizeStored(call.To) : call.To;
            model.RemoteNumber = call.Direction == CallDirectionEnum.Inbound ? call.From : call.To;
            model.Direction = call.Direction.ToString();
            model.Status = call.Status.ToString();
            model.IsActive = CallSessionRepository.ActiveStatuses.Contains(call.Status);
            model.IsAnswered = call.AnsweredTime.HasValue;
            model.StartTime = call.StartTime;
            model.AnsweredTime = call.AnsweredTime;
            model.EndTime = call.EndTime;
            model.DurationSeconds = call.DurationSeconds;
            model.AudioSampleRate = call.AudioSampleRate;
            model.ListenState = CallListenManager.GetListenState(call.Status).ToString();
            model.PlanCode = call.PlanCode;
            return model;
        }

        private static MessageHistoryItemModel MapMessage(MessageData message, (Dictionary<string, string> phoneNumbers, Dictionary<string, string> modems) names)
        {
            return new MessageHistoryItemModel
            {
                Id = message.Id,
                PhoneNumberId = message.PhoneNumberId,
                PhoneNumberName = names.phoneNumbers.GetValueOrDefault(message.PhoneNumberId),
                ModemIMEI = message.ModemIMEI,
                ModemName = names.modems.GetValueOrDefault(message.ModemIMEI),
                From = message.Direction == MessageDirectionEnum.Outbound ? PhoneNumberFormatter.NormalizeStored(message.From) : message.From,
                To = message.Direction == MessageDirectionEnum.Inbound ? PhoneNumberFormatter.NormalizeStored(message.To) : message.To,
                RemoteNumber = message.Direction == MessageDirectionEnum.Inbound ? message.From : message.To,
                Body = message.Body,
                IsIncomplete = message.IsIncomplete,
                PartsReceived = message.PartsReceived,
                PartsExpected = message.PartsExpected,
                HasUnreadableText = message.HasUnreadableText,
                Direction = message.Direction.ToString(),
                Status = message.Status.ToString(),
                CreatedAt = message.CreatedAt,
                SentAt = message.SentAt,
                DeliveredAt = message.DeliveredAt,
                ErrorMessage = string.IsNullOrEmpty(message.ErrorMessage) ? null : message.ErrorMessage
            };
        }
    }
}
