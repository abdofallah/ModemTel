namespace MTInfrastructure.Helpers
{
    public static class HttpUrl
    {
        public static string GetHost(string? url)
        {
            return Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : "an invalid address";
        }

        public static bool IsValid(string? url)
        {
            return TryResolve(null, url, out _);
        }

        public static bool TryResolve(string? baseUrl, string? url, out Uri result)
        {
            result = null!;
            if (string.IsNullOrWhiteSpace(url)) return false;

            Uri? resolved;
            if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri))
            {
                if (!Uri.TryCreate(baseUri, url.Trim(), out resolved)) return false;
            }
            else if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out resolved))
            {
                return false;
            }

            if (resolved.Scheme != Uri.UriSchemeHttp && resolved.Scheme != Uri.UriSchemeHttps) return false;

            result = resolved;
            return true;
        }
    }
}
