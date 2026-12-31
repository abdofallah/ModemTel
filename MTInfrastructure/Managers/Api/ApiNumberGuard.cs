using MTCore.Entities.Api;
using MTCore.Models.Phone.Call;
using MTCore.Models.Phone.Message;
using MTInfrastructure.Repositories.Phone;

namespace MTInfrastructure.Managers.Api
{
    public enum ApiNumberScopeEnum { NumberList, Number, NumberAddress, ResourceList, NewResource, Call, Message, Recording }

    [AttributeUsage(AttributeTargets.Method)]
    public class ApiNumberScopeAttribute : Attribute
    {
        public ApiNumberScopeEnum Scope { get; }

        public ApiNumberScopeAttribute(ApiNumberScopeEnum scope)
        {
            Scope = scope;
        }
    }

    public interface IApiNumberLookup
    {
        Task<string?> GetNumberIdOfCall(string callId);
        Task<string?> GetNumberIdOfMessage(string messageId);
        Task<string?> GetNumberIdOfRecording(string recordingId);
        Task<string?> GetNumberIdOfAddress(string userId, string countryCode, string number);
    }

    public class ApiNumberLookup : IApiNumberLookup
    {
        private readonly CallSessionRepository _callSessionRepository;
        private readonly MessageRepository _messageRepository;
        private readonly PhoneNumberRepository _phoneNumberRepository;
        private readonly IRecordingStore _recordingStore;

        public ApiNumberLookup(CallSessionRepository callSessionRepository, MessageRepository messageRepository, PhoneNumberRepository phoneNumberRepository, IRecordingStore recordingStore)
        {
            _callSessionRepository = callSessionRepository;
            _messageRepository = messageRepository;
            _phoneNumberRepository = phoneNumberRepository;
            _recordingStore = recordingStore;
        }

        public async Task<string?> GetNumberIdOfCall(string callId)
        {
            return (await _callSessionRepository.GetCallSessionById(callId))?.PhoneNumberId;
        }

        public async Task<string?> GetNumberIdOfMessage(string messageId)
        {
            return (await _messageRepository.GetMessageById(messageId))?.PhoneNumberId;
        }

        public async Task<string?> GetNumberIdOfRecording(string recordingId)
        {
            return (await _recordingStore.Get(recordingId))?.PhoneNumberId;
        }

        public async Task<string?> GetNumberIdOfAddress(string userId, string countryCode, string number)
        {
            return (await _phoneNumberRepository.GetPhoneNumberByCountryCodeAndNumber(userId, countryCode, number))?.Id;
        }
    }

    public class ApiNumberGuard
    {
        public const string MissingId = "000000000000000000000000";
        public const string MissingNumber = "0";

        private readonly IApiNumberLookup _lookup;

        public ApiNumberGuard(IApiNumberLookup lookup)
        {
            _lookup = lookup;
        }

        public static IReadOnlyCollection<string>? GetAllowedNumbers(ApiKeyData key)
        {
            return key.NumberAccess == ApiNumberAccessEnum.All ? null : key.PhoneNumberIds ?? new List<string>();
        }

        public static bool CanUse(ApiKeyData key, string? phoneNumberId)
        {
            var allowed = GetAllowedNumbers(key);
            return allowed == null || (!string.IsNullOrEmpty(phoneNumberId) && allowed.Contains(phoneNumberId));
        }

        public async Task HideForbidden(ApiKeyData key, ApiNumberScopeEnum scope, IDictionary<string, object?> arguments)
        {
            if (GetAllowedNumbers(key) == null) return;

            switch (scope)
            {
                case ApiNumberScopeEnum.NumberList:
                    return;

                case ApiNumberScopeEnum.Number:
                    if (GetText(arguments, "id") is { } numberId && !CanUse(key, numberId)) arguments["id"] = MissingId;
                    return;

                case ApiNumberScopeEnum.ResourceList:
                    if (GetText(arguments, "phoneNumberId") is { } listNumberId && !CanUse(key, listNumberId)) arguments["phoneNumberId"] = MissingId;
                    return;

                case ApiNumberScopeEnum.NumberAddress:
                    if (GetText(arguments, "countryCode") is not { } countryCode || GetText(arguments, "number") is not { } number) return;
                    if (await _lookup.GetNumberIdOfAddress(key.UserId, countryCode, number) is { } addressId && !CanUse(key, addressId)) arguments["number"] = MissingNumber;
                    return;

                case ApiNumberScopeEnum.NewResource:
                    HideInModel(key, arguments);
                    return;

                case ApiNumberScopeEnum.Call:
                    await HideResource(key, arguments, _lookup.GetNumberIdOfCall);
                    return;

                case ApiNumberScopeEnum.Message:
                    await HideResource(key, arguments, _lookup.GetNumberIdOfMessage);
                    return;

                case ApiNumberScopeEnum.Recording:
                    await HideResource(key, arguments, _lookup.GetNumberIdOfRecording);
                    return;

                default:
                    throw new InvalidOperationException($"No number check exists for {scope}");
            }
        }

        private static void HideInModel(ApiKeyData key, IDictionary<string, object?> arguments)
        {
            switch (arguments.TryGetValue("model", out var model) ? model : null)
            {
                case CallInitiateModel call:
                    if (!string.IsNullOrEmpty(call.PhoneNumberId) && !CanUse(key, call.PhoneNumberId)) call.PhoneNumberId = MissingId;
                    return;
                case MessageSendModel message:
                    if (!string.IsNullOrEmpty(message.PhoneNumberId) && !CanUse(key, message.PhoneNumberId)) message.PhoneNumberId = MissingId;
                    return;
                case null:
                    return;
                default:
                    throw new InvalidOperationException("No number check exists for this request");
            }
        }

        private static async Task HideResource(ApiKeyData key, IDictionary<string, object?> arguments, Func<string, Task<string?>> getNumberId)
        {
            if (GetText(arguments, "id") is not { } id) return;
            if (await getNumberId(id) is { } numberId && !CanUse(key, numberId)) arguments["id"] = MissingId;
        }

        private static string? GetText(IDictionary<string, object?> arguments, string name)
        {
            return arguments.TryGetValue(name, out var value) && value is string { Length: > 0 } text ? text : null;
        }
    }
}
