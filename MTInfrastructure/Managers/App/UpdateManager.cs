using Microsoft.Extensions.Logging;
using MTCore.Entities.Helpers;
using MTCore.Models.App;
using MTInfrastructure.Helpers;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Managers.App
{
    public class UpdateOptions
    {
        public bool Enabled { get; set; } = true;
        public string Repository { get; set; } = "abdofallah/ModemTel";
    }

    public class UpdateManager
    {
        private static readonly TimeSpan MinCheckInterval = TimeSpan.FromMinutes(1);

        private readonly UpdateOptions _options;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly NotificationManager _notificationManager;
        private readonly ILogger<UpdateManager> _logger;
        private readonly SemaphoreSlim _checkLock = new SemaphoreSlim(1, 1);

        private UpdateStatusModel _status;

        public UpdateManager(
            string currentVersion,
            UpdateOptions options,
            IHttpClientFactory httpClientFactory,
            NotificationManager notificationManager,
            ILogger<UpdateManager> logger)
        {
            CurrentVersion = currentVersion;
            _options = options;
            _httpClientFactory = httpClientFactory;
            _notificationManager = notificationManager;
            _logger = logger;
            _status = new UpdateStatusModel { IsEnabled = options.Enabled, CurrentVersion = currentVersion };
        }

        public string CurrentVersion { get; }

        public FunctionReturnResult<UpdateStatusModel> GetStatus()
        {
            return new FunctionReturnResult<UpdateStatusModel> { Success = true, Data = _status };
        }

        public async Task<FunctionReturnResult<UpdateStatusModel>> CheckForUpdates()
        {
            if (!_options.Enabled)
            {
                return new FunctionReturnResult<UpdateStatusModel>
                {
                    Code = "CheckForUpdates:DISABLED",
                    Message = "Update checks are turned off in the server settings"
                };
            }

            await _checkLock.WaitAsync();
            try
            {
                if (_status.LastCheckedAt == null || DateTime.UtcNow - _status.LastCheckedAt >= MinCheckInterval)
                {
                    _status = await LoadStatus();
                    if (_status.IsUpdateAvailable && _status.ReleaseUrl != null)
                    {
                        await _notificationManager.NotifyUpdateAvailable(_status.LatestVersion!, _status.ReleaseUrl);
                    }
                }
            }
            finally
            {
                _checkLock.Release();
            }

            return GetStatus();
        }

        private async Task<UpdateStatusModel> LoadStatus()
        {
            var status = new UpdateStatusModel { IsEnabled = true, CurrentVersion = CurrentVersion, LastCheckedAt = DateTime.UtcNow };

            if (!Regex.IsMatch(_options.Repository, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$"))
            {
                status.LastError = "Updates:Repository is not a valid GitHub repository name";
                return status;
            }

            try
            {
                using var httpClient = _httpClientFactory.CreateClient("GitHubClient");
                using var response = await httpClient.GetAsync($"https://api.github.com/repos/{_options.Repository}/releases/latest");
                if (response.StatusCode == HttpStatusCode.NotFound) return status;
                response.EnsureSuccessStatusCode();

                ApplyRelease(status, await response.Content.ReadAsStringAsync());
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Could not check for updates: {ex.Message}");
                status.LastError = "Could not read the releases from GitHub";
            }
            return status;
        }

        public static void ApplyRelease(UpdateStatusModel status, string releaseJson)
        {
            using var document = JsonDocument.Parse(releaseJson);
            var release = document.RootElement;

            string? tag = GetString(release, "tag_name");
            string? url = GetString(release, "html_url");

            status.LatestVersion = tag?.TrimStart('v', 'V');
            status.ReleaseName = GetString(release, "name");
            status.ReleaseUrl = url != null && url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) ? url : null;
            status.PublishedAt = release.TryGetProperty("published_at", out var published) && published.ValueKind == JsonValueKind.String && published.TryGetDateTimeOffset(out var date)
                ? date.UtcDateTime
                : null;
            status.IsUpdateAvailable = ReleaseVersion.IsNewer(tag, status.CurrentVersion);
        }

        private static string? GetString(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
    }
}
