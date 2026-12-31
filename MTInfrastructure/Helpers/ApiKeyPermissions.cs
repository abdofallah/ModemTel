using MTCore.Entities.Api;

namespace MTInfrastructure.Helpers
{
    public static class ApiKeyPermissions
    {
        public static string? GetDeniedReason(string? path, string method, ApiKeyData apiKey)
        {
            if (IsUnder(path, "/api/v1/numbers") && !method.Equals("GET", StringComparison.OrdinalIgnoreCase) && !apiKey.CanManagePhoneNumbers)
            {
                return "This API key doesn't have permission to start balance checks";
            }

            if (IsUnder(path, "/api/v1/calls") && !apiKey.CanMakeCalls)
            {
                return "This API key doesn't have permission to make calls";
            }

            if (IsUnder(path, "/api/v1/messages") && !apiKey.CanSendSms)
            {
                return "This API key doesn't have permission to send messages";
            }

            if (IsUnder(path, "/api/v1/recordings") && !apiKey.CanManageRecordings)
            {
                return "This API key doesn't have permission to use recordings";
            }

            return null;
        }

        private static bool IsUnder(string? path, string prefix)
        {
            return path != null
                && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && (path.Length == prefix.Length || path[prefix.Length] == '/');
        }
    }
}
