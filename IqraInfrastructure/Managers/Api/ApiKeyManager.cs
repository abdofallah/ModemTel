using IqraCore.Entities.Api;
using IqraCore.Entities.Helpers;
using IqraCore.Models.Api;
using IqraInfrastructure.Repositories.Api;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;

namespace IqraInfrastructure.Managers.Api
{
    public class ApiKeyManager
    {
        private readonly ApiKeyRepository _apiKeyRepository;
        private readonly ILogger<ApiKeyManager> _logger;

        public ApiKeyManager(ApiKeyRepository apiKeyRepository, ILogger<ApiKeyManager> logger)
        {
            _apiKeyRepository = apiKeyRepository;
            _logger = logger;
        }

        public async Task<FunctionReturnResult<List<ApiKeyResponseModel>>> GetApiKeys(string? userId = null)
        {
            var result = new FunctionReturnResult<List<ApiKeyResponseModel>>();

            try
            {
                var keys = await _apiKeyRepository.GetApiKeys(userId);
                var models = new List<ApiKeyResponseModel>();

                foreach (var key in keys)
                {
                    models.Add(new ApiKeyResponseModel
                    {
                        Id = key.Id,
                        Name = key.Name,
                        Key = MaskApiKey(key.KeyValue),
                        IsActive = key.IsActive,
                        CanManagePhoneNumbers = key.CanManagePhoneNumbers,
                        CanMakeCalls = key.CanMakeCalls,
                        CanSendSms = key.CanSendSms,
                        CreatedAt = key.CreatedAt.ToString("o"),
                        LastUsed = key.LastUsed == null ? null : key.LastUsed.Value.ToString("o")
                    });
                }

                result.Success = true;
                result.Data = models;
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

                var key = new ApiKeyData
                {
                    UserId = userId,
                    Name = model.Name,
                    KeyValue = GenerateApiKey(),
                    IsActive = true,
                    CanManagePhoneNumbers = model.CanManagePhoneNumbers,
                    CanMakeCalls = model.CanMakeCalls,
                    CanSendSms = model.CanSendSms,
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
                result.Data = new ApiKeyResponseModel
                {
                    Id = key.Id,
                    Name = key.Name,
                    Key = key.KeyValue, // Return full key only on creation
                    IsActive = key.IsActive,
                    CanManagePhoneNumbers = key.CanManagePhoneNumbers,
                    CanMakeCalls = key.CanMakeCalls,
                    CanSendSms = key.CanSendSms,
                    CreatedAt = key.CreatedAt.ToString("o"),
                    LastUsed = null
                };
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
