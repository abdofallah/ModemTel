using Microsoft.Extensions.Logging;
using MTCore.Entities.Phone.Call;
using System.Web;

namespace MTInfrastructure.Managers.ModemTelML
{
    public class ModemTelMLFetcherService
    {
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<ModemTelMLFetcherService> _logger;

        public ModemTelMLFetcherService(IHttpClientFactory httpClientFactory, ILogger<ModemTelMLFetcherService> logger)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        public async Task<(string? ModemTelML, CallSessionData CallSession)> FetchMLAsync(
            CallSessionData callSession,
            string voiceUrl,
            string voiceMethod,
            string? fallbackUrl = null,
            string? fallbackMethod = null)
        {
            string? mlResult = await AttemptFetchAsync(callSession, voiceUrl, voiceMethod, isFallback: false);

            if (mlResult == null && !string.IsNullOrEmpty(fallbackUrl) && !string.IsNullOrEmpty(fallbackMethod))
            {
                _logger.LogWarning($"CallSid {callSession.Id}: Primary VoiceUrl failed or returned no content. Attempting FallbackUrl: {fallbackUrl}");
                callSession.Status = CallStatusEnum.FetchingFallbackML; // Optional: Track this state
                // You might want to send a status callback here about the fallback attempt
                mlResult = await AttemptFetchAsync(callSession, fallbackUrl, fallbackMethod, isFallback: true);
            }

            return (mlResult, callSession);
        }

        private async Task<string?> AttemptFetchAsync(
            CallSessionData callSession,
            string url,
            string method,
            bool isFallback)
        {
            var client = _httpClientFactory.CreateClient("ModemTelMLClient"); // Configure this client in Program.cs

            // Parameters to send to the client's VoiceUrl
            var parameters = new Dictionary<string, string?>
            {
                { "CallSid", callSession.Id },
                { "To", callSession.To }, // Your ModemTel number
                { "From", callSession.From }, // The caller's number
                { "Direction", callSession.Direction.ToString().ToLowerInvariant() }, // "inbound"
                { "CallStatus", callSession.Status.ToString() } // "ringing" initially
                // Add any other parameters Twilio typically sends (e.g., AccountSid, ApiVersion)
            };

            HttpResponseMessage? response = null;
            HttpContent? content = null;

            try
            {
                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase))
                {
                    content = new FormUrlEncodedContent(parameters!); // Nullable aware
                    response = await client.PostAsync(url, content);
                }
                else if (method.Equals("GET", StringComparison.OrdinalIgnoreCase))
                {
                    var uriBuilder = new UriBuilder(url);
                    var query = HttpUtility.ParseQueryString(uriBuilder.Query);
                    foreach (var param in parameters)
                    {
                        if (param.Value != null) query[param.Key] = param.Value;
                    }
                    uriBuilder.Query = query.ToString();
                    response = await client.GetAsync(uriBuilder.ToString());
                }
                else
                {
                    _logger.LogError($"CallSid {callSession.Id}: Unsupported VoiceMethod '{method}' for URL: {url}.");
                    return null;
                }

                if (response.IsSuccessStatusCode)
                {
                    string responseBody = await response.Content.ReadAsStringAsync();
                    if (string.IsNullOrWhiteSpace(responseBody))
                    {
                        _logger.LogWarning($"CallSid {callSession.Id}: VoiceUrl {(isFallback ? "(Fallback) " : "")}{url} returned success status but empty body.");
                        return null; // Or treat as error/empty response
                    }
                    // Basic validation: Check if it looks like XML.
                    if (!responseBody.TrimStart().StartsWith("<Response", StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogWarning($"CallSid {callSession.Id}: VoiceUrl {(isFallback ? "(Fallback) " : "")}{url} returned non-XML or unexpected content: {responseBody.Substring(0, Math.Min(responseBody.Length, 100))}");
                        return null;
                    }
                    return responseBody;
                }
                else
                {
                    _logger.LogWarning(
                        $"CallSid {callSession.Id}: Error fetching ModemTelML from {(isFallback ? "(Fallback) " : "")}{url}. Status: {response.StatusCode}. Body: {await response.Content.ReadAsStringAsync()}");
                    return null;
                }
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, $"CallSid {callSession.Id}: HttpRequestException fetching ModemTelML from {(isFallback ? "(Fallback) " : "")}{url}.");
                return null;
            }
            catch (TaskCanceledException ex) // Handles timeouts
            {
                _logger.LogError(ex, $"CallSid {callSession.Id}: TaskCanceledException (Timeout) fetching ModemTelML from {(isFallback ? "(Fallback) " : "")}{url}.");
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"CallSid {callSession.Id}: General exception fetching ModemTelML from {(isFallback ? "(Fallback) " : "")}{url}.");
                return null;
            }
            finally
            {
                content?.Dispose();
                response?.Dispose();
            }
        }
    }
}
