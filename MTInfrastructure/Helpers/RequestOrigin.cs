namespace MTInfrastructure.Helpers
{
    public static class RequestOrigin
    {
        public static bool IsSameHost(string? origin, string? host)
        {
            if (string.IsNullOrEmpty(host) || !HttpUrl.TryResolve(null, origin, out var originUri)) return false;
            if (!Uri.TryCreate($"{originUri.Scheme}://{host}", UriKind.Absolute, out var hostUri)) return false;

            return originUri.Host.Equals(hostUri.Host, StringComparison.OrdinalIgnoreCase) && originUri.Port == hostUri.Port;
        }
    }
}
