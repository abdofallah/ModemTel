using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MTCore.Entities.Helpers;
using MTCore.Entities.Proxy;
using MTCore.Interfaces.Proxy;
using MTCore.Models.Proxy;
using MTInfrastructure.Helpers;
using MTInfrastructure.Managers.Live;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MTInfrastructure.Managers.Proxy
{
    public class ProxyManager : IHostedService
    {
        private const int MinPasswordLength = 8;
        private const int MaxLoginBytes = 255;
        private const int MaxAllowedClients = 50;

        private readonly IProxyStore _store;
        private readonly IProxyModemSource _modems;
        private readonly IDataUsagePlan _plan;
        private readonly LiveEventsManager _liveEvents;
        private readonly ILogger<ProxyManager> _logger;
        private readonly ProxyTimings _timings;

        private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly ConcurrentDictionary<string, IModemDataPath> _dataPaths = new ConcurrentDictionary<string, IModemDataPath>();
        private readonly ConcurrentDictionary<string, RunningProxy> _running = new ConcurrentDictionary<string, RunningProxy>();
        private readonly ConcurrentDictionary<string, FunctionReturnResult> _startErrors = new ConcurrentDictionary<string, FunctionReturnResult>();
        private readonly Dictionary<string, string> _published = new Dictionary<string, string>();
        private List<ProxyOpenUseData>? _unfinishedUses = null;
        private Task _loop = Task.CompletedTask;

        public ProxyManager(IProxyStore store, IProxyModemSource modems, IDataUsagePlan plan, LiveEventsManager liveEvents, ILogger<ProxyManager> logger, ProxyTimings? timings = null)
        {
            _store = store;
            _modems = modems;
            _plan = plan;
            _liveEvents = liveEvents;
            _logger = logger;
            _timings = timings ?? new ProxyTimings();
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            _loop = Task.Run(Run);
            return Task.CompletedTask;
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            _stop.Cancel();
            await _loop;

            await _lock.WaitAsync();
            try
            {
                await Task.WhenAll(_running.Values.Select(r => r.Server.Stop()));
                _running.Clear();
            }
            finally
            {
                _lock.Release();
            }
        }

        public async Task<FunctionReturnResult<List<ProxyModel>>> GetProxies(DateTime? from)
        {
            var result = new FunctionReturnResult<List<ProxyModel>>();
            try
            {
                var configs = (await _store.GetConfigs()).ToDictionary(c => c.IMEI);
                result.Data = new List<ProxyModel>();
                foreach (var modem in await _modems.GetModems())
                {
                    result.Data.Add(await CreateModel(modem, configs.GetValueOrDefault(modem.IMEI), from));
                }
                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading the proxies");
                result.Data = null;
                result.Code = "GetProxies:FAILED";
                result.Message = "Could not read the proxies";
                return result;
            }
        }

        public async Task<FunctionReturnResult<ProxyModel>> GetProxy(string imei, DateTime? from)
        {
            var result = new FunctionReturnResult<ProxyModel>();
            try
            {
                var modem = await FindModem(imei);
                if (modem == null)
                {
                    result.Code = "GetProxy:NOT_FOUND";
                    result.Message = "Modem not found";
                    return result;
                }

                result.Data = await CreateModel(modem, (await _store.GetConfigs()).FirstOrDefault(c => c.IMEI == imei), from);
                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading the proxy");
                result.Code = "GetProxy:FAILED";
                result.Message = "Could not read the proxy";
                return result;
            }
        }

        public async Task<FunctionReturnResult<ProxyModel>> SaveProxy(string imei, ProxySaveModel model, DateTime? from)
        {
            await _lock.WaitAsync();
            try
            {
                var modems = await _modems.GetModems();
                var modem = modems.FirstOrDefault(m => m.IMEI == imei);
                if (modem == null) return SaveError("NOT_FOUND", "Modem not found");

                var configs = await _store.GetConfigs();
                var old = configs.FirstOrDefault(c => c.IMEI == imei);

                var created = CreateConfig(imei, model, old, configs, modems);
                if (!created.Success) return new FunctionReturnResult<ProxyModel> { Code = created.Code, Message = created.Message };

                if (model.IsEnabled)
                {
                    var available = await GetDataPath(imei).CheckAvailable(CancellationToken.None);
                    if (ProxyCodes.IsUnavailable(available.Code)) return SaveError("NOT_AVAILABLE", available.Message!);
                }

                if (!await _store.SaveConfig(created.Data!)) return SaveError("FAILED", "Could not save the proxy");

                if (!_stop.IsCancellationRequested) await Apply(modem, created.Data!);
                return new FunctionReturnResult<ProxyModel> { Success = true, Data = await CreateModel(modem, created.Data, from) };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving the proxy");
                return SaveError("FAILED", "Could not save the proxy");
            }
            finally
            {
                _lock.Release();
            }
        }

        private async Task Run()
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    await _lock.WaitAsync(_stop.Token);
                    try
                    {
                        await FinishOldUses();
                        await ApplyAll();
                    }
                    finally
                    {
                        _lock.Release();
                    }
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error while updating the proxies");
                }

                try
                {
                    await Task.Delay(_timings.Monitor, _stop.Token);
                }
                catch (OperationCanceledException) { return; }
            }
        }

        private async Task FinishOldUses()
        {
            _unfinishedUses ??= await _store.GetOpenUses();
            foreach (var use in _unfinishedUses.ToList())
            {
                try
                {
                    var result = await _plan.CommitData(use.PhoneNumberId, use.Id, use.Bytes);
                    if (!result.Success)
                    {
                        _logger.LogWarning("The plan did not accept earlier data use of the proxy: {Code}", result.Code);
                        continue;
                    }
                    await _store.DeleteOpenUse(use.Id);
                    _unfinishedUses.Remove(use);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Could not add earlier data use of the proxy to the plan");
                }
            }
        }

        private async Task ApplyAll()
        {
            var modems = (await _modems.GetModems()).ToDictionary(m => m.IMEI);
            var configs = (await _store.GetConfigs()).ToDictionary(c => c.IMEI);

            foreach (string imei in _running.Keys.Where(i => !modems.ContainsKey(i) || !configs.ContainsKey(i)))
            {
                await StopServer(imei);
            }
            foreach (var modem in modems.Values)
            {
                var config = configs.GetValueOrDefault(modem.IMEI);
                if (config != null) await Apply(modem, config);
                await PublishChange(modem, config);
            }
        }

        private async Task Apply(ProxyModemInfo modem, ProxyConfigData config)
        {
            if (_running.TryGetValue(modem.IMEI, out var running))
            {
                if (config.IsEnabled && running.UpdatedAt == config.UpdatedAt && running.PhoneNumberId == modem.PhoneNumberId) return;
                await StopServer(modem.IMEI);
            }

            _startErrors.TryRemove(modem.IMEI, out _);
            if (!config.IsEnabled) return;

            var dataPath = GetDataPath(modem.IMEI);
            var available = await dataPath.CheckAvailable(CancellationToken.None);
            if (ProxyCodes.IsUnavailable(available.Code)) return;

            var meter = new ProxyDataMeter(_plan, _store, modem.IMEI, modem.PhoneNumberId, _timings.Period, _logger);
            var server = new ProxyServer(config, dataPath, meter, IsModemAddress, _timings, _logger);
            var started = await server.Start();
            if (!started.Success)
            {
                _startErrors[modem.IMEI] = started;
                return;
            }
            _running[modem.IMEI] = new RunningProxy(server, config.UpdatedAt, modem.PhoneNumberId);
        }

        private async Task StopServer(string imei)
        {
            if (_running.TryRemove(imei, out var running)) await running.Server.Stop();
        }

        private async Task PublishChange(ProxyModemInfo modem, ProxyConfigData? config)
        {
            if (!_liveEvents.HasConnections) return;

            var data = new { imei = modem.IMEI, settings = CreateSettings(config), status = await GetStatus(modem.IMEI, config) };
            string text = JsonSerializer.Serialize(data);
            if (_published.GetValueOrDefault(modem.IMEI) == text) return;

            _published[modem.IMEI] = text;
            _liveEvents.Publish("proxy.updated", data);
        }

        private IModemDataPath GetDataPath(string imei)
        {
            return _dataPaths.GetOrAdd(imei, _modems.CreateDataPath);
        }

        private bool IsModemAddress(IPAddress address)
        {
            return _dataPaths.Values.Any(p => p.OwnsAddress(address));
        }

        private async Task<ProxyModemInfo?> FindModem(string imei)
        {
            return (await _modems.GetModems()).FirstOrDefault(m => m.IMEI == imei);
        }

        private async Task<ProxyModel> CreateModel(ProxyModemInfo modem, ProxyConfigData? config, DateTime? from)
        {
            var model = new ProxyModel
            {
                Imei = modem.IMEI,
                ModemName = modem.Name,
                PhoneNumberId = modem.PhoneNumberId,
                Settings = CreateSettings(config),
                Status = await GetStatus(modem.IMEI, config)
            };
            if (from != null) model.DataToday = await _store.GetUsage(modem.IMEI, modem.PhoneNumberId, from.Value);
            if (modem.PhoneNumberId == null) return model;

            model.CycleStart = await _plan.GetDataCycleStart(modem.PhoneNumberId);
            if (model.CycleStart != null) model.DataThisCycle = await _store.GetUsage(modem.IMEI, modem.PhoneNumberId, model.CycleStart.Value);
            return model;
        }

        private async Task<ProxyStatusModel> GetStatus(string imei, ProxyConfigData? config)
        {
            if (_running.TryGetValue(imei, out var running)) return running.Server.GetStatus();

            var available = await GetDataPath(imei).CheckAvailable(CancellationToken.None);
            if (ProxyCodes.IsUnavailable(available.Code))
            {
                return new ProxyStatusModel { State = ProxyStateEnum.Unavailable, Code = available.Code, Message = available.Message };
            }
            if (config is not { IsEnabled: true }) return new ProxyStatusModel();
            if (_startErrors.TryGetValue(imei, out var error))
            {
                return new ProxyStatusModel { State = ProxyStateEnum.Error, Code = error.Code, Message = error.Message };
            }
            return new ProxyStatusModel { State = ProxyStateEnum.WaitingForData, Code = available.Code, Message = available.Message ?? "The proxy is starting" };
        }

        private static ProxySettingsModel CreateSettings(ProxyConfigData? config)
        {
            config ??= new ProxyConfigData();
            return new ProxySettingsModel
            {
                IsEnabled = config.IsEnabled,
                Type = config.Type,
                ListenAddress = config.ListenAddress,
                Port = config.Port,
                Username = config.Username,
                HasPassword = config.PasswordHash != null,
                MaxConnections = config.MaxConnections,
                IdleTimeoutSeconds = config.IdleTimeoutSeconds,
                AllowedClients = config.AllowedClients,
                AllowPrivateAddresses = config.AllowPrivateAddresses,
                NameServer = config.NameServer
            };
        }

        private static FunctionReturnResult<ProxyConfigData> CreateConfig(string imei, ProxySaveModel model, ProxyConfigData? old, List<ProxyConfigData> configs, List<ProxyModemInfo> modems)
        {
            if (!Enum.IsDefined(model.Type)) return ConfigError("INVALID_TYPE", "Choose HTTP, SOCKS5 or both");

            if (!IPAddress.TryParse(model.ListenAddress?.Trim(), out var address) || address.IsIPv6Multicast || address.Equals(IPAddress.Broadcast) ||
                (address.AddressFamily == AddressFamily.InterNetwork && address.GetAddressBytes()[0] is >= 224 and <= 239))
            {
                return ConfigError("INVALID_ADDRESS", "Enter an IP address of this PC, for example 127.0.0.1");
            }

            if (model.Port is < 1 or > 65535) return ConfigError("INVALID_PORT", "The port must be between 1 and 65535");
            var portOwner = !model.IsEnabled ? null : modems.FirstOrDefault(m => m.IMEI != imei && configs.Any(c => c.IMEI == m.IMEI && c.IsEnabled && c.Port == model.Port));
            if (portOwner != null)
            {
                string owner = string.IsNullOrWhiteSpace(portOwner.Name) ? "another modem" : $"\"{portOwner.Name}\"";
                return ConfigError("PORT_IN_USE", $"Port {model.Port} is used by the proxy of {owner}, which is switched on. Choose another port");
            }

            if (model.MaxConnections is < 1 or > 1000) return ConfigError("INVALID_LIMITS", "Allow between 1 and 1000 connections");
            if (model.IdleTimeoutSeconds is < 10 or > 3600) return ConfigError("INVALID_LIMITS", "The idle time must be between 10 and 3600 seconds");

            string? username = string.IsNullOrWhiteSpace(model.Username) ? null : model.Username.Trim();
            string? passwordHash = null;
            if (username == null)
            {
                if (!string.IsNullOrEmpty(model.Password)) return ConfigError("INVALID_LOGIN", "Enter a username for this password");
            }
            else
            {
                if (username.Contains(':') || username.Any(char.IsControl) || Encoding.UTF8.GetByteCount(username) > MaxLoginBytes)
                {
                    return ConfigError("INVALID_LOGIN", "The username is too long or has a colon in it");
                }

                if (string.IsNullOrEmpty(model.Password))
                {
                    passwordHash = old?.PasswordHash;
                    if (passwordHash == null) return ConfigError("INVALID_LOGIN", "Enter a password for this username");
                }
                else
                {
                    if (model.Password.Length < MinPasswordLength || model.Password.Any(char.IsControl) || Encoding.UTF8.GetByteCount(model.Password) > MaxLoginBytes)
                    {
                        return ConfigError("INVALID_LOGIN", $"The password must have {MinPasswordLength} to {MaxLoginBytes} characters");
                    }
                    passwordHash = PasswordHasher.Hash(model.Password);
                }
            }
            if (!IPAddress.IsLoopback(address) && username == null)
            {
                return ConfigError("LOGIN_REQUIRED", "Other devices can reach this address, so a username and password are required");
            }

            var clients = (model.AllowedClients ?? new List<string>()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct().ToList();
            if (clients.Count > MaxAllowedClients || !ProxyAddress.TryParseClients(clients, out _))
            {
                return ConfigError("INVALID_CLIENTS", $"Enter up to {MaxAllowedClients} addresses or networks, for example 192.168.1.20 or 192.168.1.0/24");
            }

            string? nameServer = string.IsNullOrWhiteSpace(model.NameServer) ? null : model.NameServer.Trim();
            if (nameServer != null && (!IPAddress.TryParse(nameServer, out var server) || server.AddressFamily != AddressFamily.InterNetwork ||
                server.ToString() != nameServer || !ProxyAddress.IsPublic(server)))
            {
                return ConfigError("INVALID_NAME_SERVER", "Enter the public IPv4 address of a name server, or leave it empty to use the operator's");
            }

            return new FunctionReturnResult<ProxyConfigData>
            {
                Success = true,
                Data = new ProxyConfigData
                {
                    IMEI = imei,
                    IsEnabled = model.IsEnabled,
                    Type = model.Type,
                    ListenAddress = address.ToString(),
                    Port = model.Port,
                    Username = username,
                    PasswordHash = passwordHash,
                    MaxConnections = model.MaxConnections,
                    IdleTimeoutSeconds = model.IdleTimeoutSeconds,
                    AllowedClients = clients,
                    AllowPrivateAddresses = model.AllowPrivateAddresses,
                    NameServer = nameServer,
                    UpdatedAt = GetSaveTime()
                }
            };
        }

        private static DateTime GetSaveTime()
        {
            long ticks = DateTime.UtcNow.Ticks;
            return new DateTime(ticks - ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
        }

        private static FunctionReturnResult<ProxyConfigData> ConfigError(string code, string message)
        {
            return new FunctionReturnResult<ProxyConfigData> { Code = "SaveProxy:" + code, Message = message };
        }

        private static FunctionReturnResult<ProxyModel> SaveError(string code, string message)
        {
            return new FunctionReturnResult<ProxyModel> { Code = "SaveProxy:" + code, Message = message };
        }

        private class RunningProxy
        {
            public ProxyServer Server { get; }
            public DateTime UpdatedAt { get; }
            public string? PhoneNumberId { get; }

            public RunningProxy(ProxyServer server, DateTime updatedAt, string? phoneNumberId)
            {
                Server = server;
                UpdatedAt = updatedAt;
                PhoneNumberId = phoneNumberId;
            }
        }
    }
}
