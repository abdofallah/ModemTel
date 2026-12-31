using Microsoft.Extensions.Logging;
using MTCore.Entities.App;
using MTCore.Entities.Helpers;
using MTCore.Models.App;
using MTInfrastructure.Helpers;
using System.Net.Http.Json;
using System.Runtime.InteropServices;

namespace MTInfrastructure.Managers.App
{
    public class TelemetryOptions
    {
        public string Endpoint { get; set; } = "https://umami.badal.om/api/send";
        public string WebsiteId { get; set; } = "0dc6df9b-3a25-4be2-bcaa-a1a68b2fb9f3";
    }

    public class TelemetryManager
    {
        public const string HttpClientName = "TelemetryClient";
        private const string HostName = "modemtel";
        private const string OtherModel = "Other";
        private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromHours(24);
        private static readonly string[] KnownModels = { "SIM7600", "SIM7670", "EG25" };

        private static readonly List<string> Sent = new List<string>
        {
            "When ModemTel was installed, a few minutes after it starts, and then once a day",
            "The ModemTel version and the operating system",
            "The models of the modems and how many there are",
            "The number of phone numbers, but not the numbers themselves"
        };
        private static readonly List<string> NeverSent = new List<string>
        {
            "Names, email addresses and passwords",
            "Phone numbers and modem serial numbers (IMEI)",
            "Calls, recordings and messages",
            "SIM plans, balances and API keys"
        };

        private readonly TelemetryOptions _options;
        private readonly string _appVersion;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<TelemetryManager> _logger;
        private readonly DateTime _startedAt = DateTime.UtcNow;
        private DateTime? _lastHeartbeat;

        public TelemetryManager(TelemetryOptions options, string appVersion, IHttpClientFactory httpClientFactory, ILogger<TelemetryManager> logger)
        {
            _options = options;
            _appVersion = appVersion;
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        public TimeSpan FirstHeartbeatDelay { get; init; } = TimeSpan.FromMinutes(5);
        public required Func<AppInformationData?> GetAppInformation { get; init; }
        public required Func<AppInformationData, Task<bool>> SaveAppInformation { get; init; }
        public required Func<Task<List<string?>>> GetModemModels { get; init; }
        public required Func<Task<int>> CountPhoneNumbers { get; init; }

        private bool IsAvailable => !string.IsNullOrWhiteSpace(_options.WebsiteId) && HttpUrl.IsValid(_options.Endpoint);
        private bool IsAllowed => IsAvailable && GetAppInformation() is { IsInitalized: true, IsTelemetryAccepted: true };

        public FunctionReturnResult<TelemetryModel> GetSettings()
        {
            return new FunctionReturnResult<TelemetryModel>
            {
                Success = true,
                Data = new TelemetryModel { IsEnabled = GetAppInformation()?.IsTelemetryAccepted ?? false, IsAvailable = IsAvailable, Sent = Sent, NeverSent = NeverSent }
            };
        }

        public async Task<FunctionReturnResult<TelemetryModel>> SaveSettings(TelemetrySaveModel model)
        {
            var current = GetAppInformation();
            if (current == null || model.IsEnabled == null || !await TrySave(current, model.IsEnabled.Value))
            {
                return new FunctionReturnResult<TelemetryModel> { Code = "SaveTelemetry:FAILED", Message = "Could not save the setting" };
            }
            return GetSettings();
        }

        public Task SendInstalled() => SendEvent("installation_complete");

        public async Task SendHeartbeat()
        {
            if (!IsAllowed || DateTime.UtcNow - _startedAt < FirstHeartbeatDelay || DateTime.UtcNow - _lastHeartbeat < HeartbeatInterval) return;

            _lastHeartbeat = DateTime.UtcNow;
            await SendEvent("heartbeat");
        }

        private async Task SendEvent(string name)
        {
            try
            {
                if (!IsAllowed) return;

                var data = new Dictionary<string, object>
                {
                    { "app_version", _appVersion },
                    { "operating_system", GetOperatingSystem() },
                    { "phone_numbers", await CountPhoneNumbers() }
                };
                var models = (await GetModemModels()).Select(GetModelName).ToList();
                data["modems"] = models.Count;
                foreach (var group in models.GroupBy(m => m)) data[$"modems_{group.Key.ToLowerInvariant()}"] = group.Count();

                if (!IsAllowed) return;
                using var request = new HttpRequestMessage(HttpMethod.Post, _options.Endpoint)
                {
                    Content = JsonContent.Create(new
                    {
                        payload = new { hostname = HostName, language = "en-US", referrer = "", screen = "1x1", title = name, url = "/", name, website = _options.WebsiteId.Trim(), data },
                        type = "event"
                    })
                };
                using var response = await _httpClientFactory.CreateClient(HttpClientName).SendAsync(request);
                if (!response.IsSuccessStatusCode) _logger.LogWarning($"Telemetry was not accepted (HTTP {(int)response.StatusCode}).");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Telemetry could not be sent: {ex.Message}");
            }
        }

        private async Task<bool> TrySave(AppInformationData current, bool isEnabled)
        {
            try
            {
                return await SaveAppInformation(new AppInformationData { Version = current.Version, IsInitalized = current.IsInitalized, ShareTelemetry = isEnabled, TelemetryChosenAt = DateTime.UtcNow });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving the telemetry setting");
                return false;
            }
        }

        public static string GetModelName(string? model)
        {
            return KnownModels.FirstOrDefault(known => model?.Contains(known, StringComparison.OrdinalIgnoreCase) == true) ?? OtherModel;
        }

        private static string GetOperatingSystem()
        {
            string name = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" : OperatingSystem.IsMacOS() ? "macOS" : "Other";
            return $"{name} {Environment.OSVersion.Version.Major} {RuntimeInformation.OSArchitecture}";
        }
    }
}
