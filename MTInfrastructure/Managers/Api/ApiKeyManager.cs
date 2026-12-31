using MTCore.Entities.Api;
using MTCore.Entities.Helpers;
using MTCore.Models.Api;
using MTInfrastructure.Repositories.Api;
using MTInfrastructure.Repositories.Phone;
using MongoDB.Driver;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;

namespace MTInfrastructure.Managers.Api
{
    public class ApiKeyManager
    {
        private readonly ApiKeyRepository _apiKeyRepository;
        private readonly PhoneNumberRepository _phoneNumberRepository;
        private readonly ILogger<ApiKeyManager> _logger;

        public ApiKeyManager(ApiKeyRepository apiKeyRepository, PhoneNumberRepository phoneNumberRepository, ILogger<ApiKeyManager> logger)
        {
            _apiKeyRepository = apiKeyRepository;
            _phoneNumberRepository = phoneNumberRepository;
            _logger = logger;
        }

        public async Task<FunctionReturnResult<List<ApiKeyResponseModel>>> GetApiKeys(string? userId = null)
        {
            var result = new FunctionReturnResult<List<ApiKeyResponseModel>>();

            try
            {
                var keys = await _apiKeyRepository.GetApiKeys(userId);

                result.Success = true;
                result.Data = keys.Select(k => MapToModel(k, MaskApiKey(k.KeyValue))).ToList();
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting API keys");
                result.Code = "GetApiKeys:1";
                result.Message = "Error retrieving API keys";
                return result;
            }
        }

        public async Task<FunctionReturnResult<ApiKeyResponseModel>> CreateApiKey(string userId, ApiKeyCreateModel model)
        {
            var result = new FunctionReturnResult<ApiKeyResponseModel>();

            try
            {
                if (string.IsNullOrWhiteSpace(model.Name))
                {
                    result.Code = "CreateApiKey:1";
                    result.Message = "API key name is required";
                    return result;
                }

                var numbers = await CheckNumbers(model, null);
                if (numbers.Ids == null)
                {
                    result.Code = $"CreateApiKey:{numbers.Code}";
                    result.Message = numbers.Message;
                    return result;
                }

                var key = new ApiKeyData
                {
                    UserId = userId,
                    Name = model.Name,
                    KeyValue = GenerateApiKey(),
                    IsActive = true,
                    CanManagePhoneNumbers = model.CanManagePhoneNumbers,
                    CanMakeCalls = model.CanMakeCalls,
                    CanSendSms = model.CanSendSms,
                    CanManageRecordings = model.CanManageRecordings,
                    NumberAccess = model.NumberAccess!.Value,
                    PhoneNumberIds = numbers.Ids,
                    CreatedAt = DateTime.UtcNow,
                    LastUsed = null
                };

                var success = await _apiKeyRepository.InsertApiKey(key);
                if (!success)
                {
                    result.Code = "CreateApiKey:2";
                    result.Message = "Failed to create API key";
                    return result;
                }

                result.Success = true;
                result.Data = MapToModel(key, key.KeyValue);
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating API key");
                result.Code = "CreateApiKey:3";
                result.Message = "Error creating API key";
                return result;
            }
        }

        public async Task<FunctionReturnResult<ApiKeyResponseModel>> UpdateApiKey(string userId, string keyId, ApiKeyCreateModel model)
        {
            var result = new FunctionReturnResult<ApiKeyResponseModel>();
            try
            {
                var key = await _apiKeyRepository.GetApiKeyById(keyId);
                if (key == null || key.UserId != userId)
                {
                    result.Code = "UpdateApiKey:NOT_FOUND";
                    result.Message = "API key not found";
                    return result;
                }
                if (string.IsNullOrWhiteSpace(model.Name))
                {
                    result.Code = "UpdateApiKey:INVALID_NAME";
                    result.Message = "API key name is required";
                    return result;
                }

                var numbers = await CheckNumbers(model, key);
                if (numbers.Ids == null)
                {
                    result.Code = $"UpdateApiKey:{numbers.Code}";
                    result.Message = numbers.Message;
                    return result;
                }

                key.Name = model.Name;
                key.CanManagePhoneNumbers = model.CanManagePhoneNumbers;
                key.CanMakeCalls = model.CanMakeCalls;
                key.CanSendSms = model.CanSendSms;
                key.CanManageRecordings = model.CanManageRecordings;
                key.NumberAccess = model.NumberAccess!.Value;
                key.PhoneNumberIds = numbers.Ids;

                bool isSaved = await _apiKeyRepository.UpdateApiKey(keyId, Builders<ApiKeyData>.Update
                    .Set(k => k.Name, key.Name)
                    .Set(k => k.CanManagePhoneNumbers, key.CanManagePhoneNumbers)
                    .Set(k => k.CanMakeCalls, key.CanMakeCalls)
                    .Set(k => k.CanSendSms, key.CanSendSms)
                    .Set(k => k.CanManageRecordings, key.CanManageRecordings)
                    .Set(k => k.NumberAccess, key.NumberAccess)
                    .Set(k => k.PhoneNumberIds, key.PhoneNumberIds));
                if (!isSaved)
                {
                    result.Code = "UpdateApiKey:NOT_FOUND";
                    result.Message = "API key not found";
                    return result;
                }

                result.Success = true;
                result.Data = MapToModel(key, MaskApiKey(key.KeyValue));
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error changing API key");
                result.Code = "UpdateApiKey:FAILED";
                result.Message = "Could not save the API key";
                return result;
            }
        }

        private async Task<(List<string>? Ids, string? Code, string? Message)> CheckNumbers(ApiKeyCreateModel model, ApiKeyData? current)
        {
            var existing = (await _phoneNumberRepository.GetPhoneNumbers()).Select(n => n.Id).ToHashSet();
            return SelectNumbers(model.NumberAccess, model.PhoneNumberIds, existing, current?.PhoneNumberIds);
        }

        public static (List<string>? Ids, string? Code, string? Message) SelectNumbers(ApiNumberAccessEnum? access, List<string>? requested, ICollection<string> existing, List<string>? current)
        {
            if (access == null || !Enum.IsDefined(access.Value)) return (null, "NUMBER_ACCESS_REQUIRED", "Choose which phone numbers this key can use");

            var ids = (requested ?? new List<string>()).Distinct().ToList();
            if (access == ApiNumberAccessEnum.All)
            {
                return ids.Count == 0 ? (ids, null, null) : (null, "INVALID_NUMBERS", "Choose all numbers or a list of numbers, not both");
            }

            var known = ids.Where(id => id != null && existing.Contains(id)).ToList();
            bool isUnknownRequested = ids.Any(id => id == null || (!existing.Contains(id) && current?.Contains(id) != true));
            return isUnknownRequested ? (null, "INVALID_NUMBERS", "One of the phone numbers does not exist") : (known, null, null);
        }

        private static ApiKeyResponseModel MapToModel(ApiKeyData key, string shownKey)
        {
            return new ApiKeyResponseModel
            {
                Id = key.Id,
                Name = key.Name,
                Key = shownKey,
                IsActive = key.IsActive,
                CanManagePhoneNumbers = key.CanManagePhoneNumbers,
                CanMakeCalls = key.CanMakeCalls,
                CanSendSms = key.CanSendSms,
                CanManageRecordings = key.CanManageRecordings,
                NumberAccess = key.NumberAccess.ToString(),
                PhoneNumberIds = key.PhoneNumberIds ?? new List<string>(),
                CreatedAt = key.CreatedAt.ToString("o"),
                LastUsed = key.LastUsed?.ToString("o")
            };
        }

        public async Task<FunctionReturnResult<bool>> DeleteApiKey(string userId, string keyId)
        {
            var result = new FunctionReturnResult<bool>();

            try
            {
                var key = await _apiKeyRepository.GetApiKeyById(keyId);
                if (key == null || key.UserId != userId)
                {
                    result.Code = "DeleteApiKey:1";
                    result.Message = "API key not found";
                    return result;
                }

                var success = await _apiKeyRepository.DeleteApiKey(keyId);
                if (!success)
                {
                    result.Code = "DeleteApiKey:2";
                    result.Message = "Failed to delete API key";
                    return result;
                }

                result.Success = true;
                result.Data = true;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting API key");
                result.Code = "DeleteApiKey:3";
                result.Message = "Error deleting API key";
                return result;
            }
        }

        public async Task<FunctionReturnResult<bool>> ValidateApiKey(string keyValue)
        {
            var result = new FunctionReturnResult<bool>();

            try
            {
                var key = await _apiKeyRepository.GetApiKeyByValue(keyValue);
                if (key == null || !key.IsActive)
                {
                    result.Code = "ValidateApiKey:1";
                    result.Message = "Invalid or inactive API key";
                    return result;
                }

                // Update last used time
                await _apiKeyRepository.UpdateApiKeyLastUsed(key.Id);

                result.Success = true;
                result.Data = true;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error validating API key");
                result.Code = "ValidateApiKey:2";
                result.Message = "Error validating API key";
                return result;
            }
        }

        public async Task<ApiKeyData> GetApiKeyData(string keyValue)
        {
            return await _apiKeyRepository.GetApiKeyByValue(keyValue);
        }

        private string GenerateApiKey()
        {
            var key = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(key);
            }
            return Convert.ToBase64String(key).Replace("+", "").Replace("/", "").Replace("=", "");
        }

        private string MaskApiKey(string keyValue)
        {
            if (string.IsNullOrEmpty(keyValue) || keyValue.Length <= 8)
                return "********";

            return keyValue.Substring(0, 4) + "..." + keyValue.Substring(keyValue.Length - 4);
        }
    }
}
