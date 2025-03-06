using IqraCore.Entities.Api;
using IqraInfrastructure.Managers.Api;
using System.Net;
using System.Text.Json;

namespace IqraPhysicalNumberApp.Middlewares
{
    public class ApiKeyAuthMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<ApiKeyAuthMiddleware> _logger;

        public ApiKeyAuthMiddleware(RequestDelegate next, ILogger<ApiKeyAuthMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context, ApiKeyManager apiKeyManager)
        {
            // Only apply to API routes
            if (!context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/api/v1/docs"))
            {
                await _next(context);
                return;
            }

            // Skip OPTIONS requests
            if (context.Request.Method == "OPTIONS")
            {
                await _next(context);
                return;
            }

            // Check for API key in header
            if (!context.Request.Headers.TryGetValue("X-API-Key", out var apiKeyHeader))
            {
                await RespondWithError(context, HttpStatusCode.Unauthorized, "API key is missing");
                return;
            }

            string apiKey = apiKeyHeader.ToString();
            if (string.IsNullOrEmpty(apiKey))
            {
                await RespondWithError(context, HttpStatusCode.Unauthorized, "API key is missing");
                return;
            }

            // Validate API key
            var validation = await apiKeyManager.ValidateApiKey(apiKey);
            if (!validation.Success)
            {
                await RespondWithError(context, HttpStatusCode.Unauthorized, "Invalid API key");
                return;
            }

            // Get the full API key data for permission checks
            ApiKeyData? apiKeyData = await apiKeyManager.GetApiKeyData(apiKey);
            if (apiKeyData == null)
            {
                await RespondWithError(context, HttpStatusCode.Unauthorized, "API key not found");
                return;
            }

            // Store API key data in the context for use in controllers
            context.Items["ApiKeyData"] = apiKeyData;

            // Check route-specific permissions
            if (context.Request.Path.StartsWithSegments("/api/numbers") &&
                context.Request.Method == "POST" &&
                !apiKeyData.CanManagePhoneNumbers)
            {
                await RespondWithError(context, HttpStatusCode.Forbidden, "This API key doesn't have permission to manage phone numbers");
                return;
            }

            if (context.Request.Path.StartsWithSegments("/api/calls") && !apiKeyData.CanMakeCalls)
            {
                await RespondWithError(context, HttpStatusCode.Forbidden, "This API key doesn't have permission to make calls");
                return;
            }

            if (context.Request.Path.StartsWithSegments("/api/messages") && !apiKeyData.CanSendSms)
            {
                await RespondWithError(context, HttpStatusCode.Forbidden, "This API key doesn't have permission to send messages");
                return;
            }

            await _next(context);
        }

        private async Task RespondWithError(HttpContext context, HttpStatusCode statusCode, string message)
        {
            context.Response.StatusCode = (int)statusCode;
            context.Response.ContentType = "application/json";

            var response = new
            {
                error = new
                {
                    message = message,
                    code = ((int)statusCode).ToString()
                }
            };

            await JsonSerializer.SerializeAsync(context.Response.Body, response);
        }
    }
}
