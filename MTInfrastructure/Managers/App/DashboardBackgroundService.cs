using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MTInfrastructure.Managers.Modem;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Managers.Phone;
using MTInfrastructure.Managers.Recordings;
using MTInfrastructure.Managers.Webhook;
using MTInfrastructure.Repositories.Modem;

namespace MTInfrastructure.Managers.App
{
    public class DashboardBackgroundService : BackgroundService
    {
        private static readonly TimeSpan LogCleanupInterval = TimeSpan.FromHours(1);

        private readonly ModemManager _modemManager;
        private readonly PlanManager _planManager;
        private readonly PlanUsageTracker _planUsageTracker;
        private readonly BalanceCheckManager _balanceCheckManager;
        private readonly UpdateManager _updateManager;
        private readonly RecordingManager _recordingManager;
        private readonly TelemetryManager _telemetryManager;
        private readonly ModemPortsService _modemPortsService;
        private readonly LongSmsReceiver _longSmsReceiver;
        private readonly WebhookManager _webhookManager;
        private readonly AppSettingsManager _appSettingsManager;
        private readonly ModemLogsRepository _modemLogsRepository;
        private readonly ILogger<DashboardBackgroundService> _logger;

        private int? _lastRetentionDays;
        private DateTime _lastLogCleanup = DateTime.MinValue;

        public DashboardBackgroundService(
            ModemManager modemManager,
            PlanManager planManager,
            PlanUsageTracker planUsageTracker,
            BalanceCheckManager balanceCheckManager,
            UpdateManager updateManager,
            RecordingManager recordingManager,
            TelemetryManager telemetryManager,
            ModemPortsService modemPortsService,
            LongSmsReceiver longSmsReceiver,
            WebhookManager webhookManager,
            AppSettingsManager appSettingsManager,
            ModemLogsRepository modemLogsRepository,
            ILogger<DashboardBackgroundService> logger)
        {
            _modemManager = modemManager;
            _planManager = planManager;
            _planUsageTracker = planUsageTracker;
            _balanceCheckManager = balanceCheckManager;
            _updateManager = updateManager;
            _recordingManager = recordingManager;
            _telemetryManager = telemetryManager;
            _modemPortsService = modemPortsService;
            _longSmsReceiver = longSmsReceiver;
            _webhookManager = webhookManager;
            _appSettingsManager = appSettingsManager;
            _modemLogsRepository = modemLogsRepository;
            _logger = logger;
        }

        protected override Task ExecuteAsync(CancellationToken stoppingToken)
        {
            return Task.WhenAll(
                RunEvery(TimeSpan.FromSeconds(1), "sending modem updates", _modemManager.PublishModemChanges, stoppingToken),
                RunEvery(TimeSpan.FromSeconds(1), "checking the plans of running calls", _planUsageTracker.CheckRunningCalls, stoppingToken),
                RunEvery(TimeSpan.FromMinutes(1), "refreshing plans", RefreshPlans, stoppingToken),
                RunEvery(TimeSpan.FromMinutes(1), "starting balance checks", _balanceCheckManager.StartDueChecks, stoppingToken),
                RunEvery(TimeSpan.FromSeconds(5), "restoring network modes", _balanceCheckManager.RestoreNetworks, stoppingToken),
                RunEvery(TimeSpan.FromSeconds(30), "deleting old modem logs", DeleteOldLogs, stoppingToken),
                RunEvery(TimeSpan.FromMinutes(1), "deleting old recordings", _recordingManager.DeleteOldRecordings, stoppingToken),
                RunEvery(TimeSpan.FromMinutes(1), "checking the disk for recordings", _recordingManager.CheckDisk, stoppingToken),
                RunEvery(TimeSpan.FromSeconds(5), "watching the connection to the helpers in the modem", _modemPortsService.WatchHelperLink, stoppingToken),
                RunEvery(TimeSpan.FromSeconds(30), "checking the helpers in the modem", _modemPortsService.RecheckHelpers, stoppingToken),
                RunEvery(TimeSpan.FromSeconds(3), "checking the stored SMS", _modemPortsService.CheckSmsStorages, stoppingToken),
                RunEvery(TimeSpan.FromSeconds(1), "sending webhooks", _webhookManager.Outbox.Pump, stoppingToken),
                RunEvery(TimeSpan.FromSeconds(10), "storing long SMS", _longSmsReceiver.DeliverDue, stoppingToken),
                RunEvery(TimeSpan.FromMinutes(1), "sending telemetry", _telemetryManager.SendHeartbeat, stoppingToken),
                RunEvery(TimeSpan.FromDays(1), "checking for updates", _updateManager.CheckForUpdates, stoppingToken)
            );
        }

        private async Task RunEvery(TimeSpan interval, string description, Func<Task> action, CancellationToken stoppingToken)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                while (!stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        await action();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, $"Error {description}");
                        await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
                    }

                    await Task.Delay(interval, stoppingToken);
                }
            }
            catch (OperationCanceledException) { /* Ignore */ }
        }

        private async Task RefreshPlans()
        {
            await _planUsageTracker.CleanUp();
            await _planManager.RefreshPlans();
        }

        private async Task DeleteOldLogs()
        {
            int? retentionDays = (await _appSettingsManager.GetSettingsData()).ModemLogRetentionDays;
            if (retentionDays is not > 0)
            {
                _lastRetentionDays = null;
                return;
            }

            if (retentionDays == _lastRetentionDays && DateTime.UtcNow - _lastLogCleanup < LogCleanupInterval) return;

            await _modemLogsRepository.DeleteOldLogs(retentionDays.Value);
            _lastRetentionDays = retentionDays;
            _lastLogCleanup = DateTime.UtcNow;
        }
    }
}
