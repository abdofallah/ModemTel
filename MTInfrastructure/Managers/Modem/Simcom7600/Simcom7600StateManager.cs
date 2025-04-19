using MTCore.Entities.Modem.Events;
using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem.Manager;
using MTCore.Entities.Modem;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Managers.Modem.Simcom7600
{
    public class Simcom7600StateManager : IDisposable
    {
        private readonly Simcom7600CommandProcessor _commandProcessor;
        private readonly ModemLogger _logger;
        private readonly ModemSettings _settings;
        private readonly CancellationTokenSource _cts;
        private Task? _monitoringTask;
        private ModemStateEnum _currentState;
        private bool _disposed;

        // Properties
        public string NetworkOperator { get; private set; } = string.Empty;
        public int SignalStrength { get; private set; }
        public ModemSimStateEnum SimState { get; private set; }
        public ModemStateEnum State => _currentState;
        public bool IsEnabled { get; private set; }
        public bool IsInitialized { get; private set; }
        public bool IsInCall { get; private set; }

        // Events
        public event EventHandler<ModemStateEventArgs>? OnStateChanged;
        public event EventHandler<NetworkEventArgs>? OnNetworkStateChanged;

        public Simcom7600StateManager(
            Simcom7600CommandProcessor commandProcessor,
            ModemLogger logger,
            ModemSettings settings)
        {
            _commandProcessor = commandProcessor;
            _logger = logger;
            _settings = settings;
            _cts = new CancellationTokenSource();
            _currentState = ModemStateEnum.Initializing;
        }

        public void StartMonitoring()
        {
            if (_monitoringTask == null || _monitoringTask.IsCompleted)
            {
                _monitoringTask = Task.Run(MonitorModemStatus);
            }
        }

        public void UpdateState(ModemStateEnum newState)
        {
            if (_currentState != newState)
            {
                _currentState = newState;
                OnStateChanged?.Invoke(this, new ModemStateEventArgs(newState));
            }
        }

        public void SetInCallState(bool isInCall)
        {
            IsInCall = isInCall;
        }

        public void SetInitialized(bool initialized)
        {
            IsInitialized = initialized;
            if (initialized && !IsEnabled)
            {
                IsEnabled = true;
            }
        }

        public async Task MonitorModemStatus()
        {
            while (!_cts.Token.IsCancellationRequested)
            {
                try
                {
                    // Only monitor when in Ready state
                    if (_currentState == ModemStateEnum.Ready)
                    {
                        await UpdateSimStatus();
                        await UpdateSignalStrength();
                        await UpdateNetworkOperator();
                    }

                    await Task.Delay(_settings.MonitoringIntervalMs, _cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error monitoring modem: {ex.Message}");
                }
            }
        }

        public async Task UpdateNetworkOperator()
        {
            if (SimState == ModemSimStateEnum.NotInserted || SimState == ModemSimStateEnum.Error)
            {
                return;
            }

            try
            {
                var result = await _commandProcessor.SendCommand("AT+COPS?", null, null, 5000, true, true);

                if (result.success && result.response.Count > 0)
                {
                    var response = result.response[0];
                    if (response.Contains("+COPS:"))
                    {
                        // Format: +COPS: <mode>[,<format>,<oper>]
                        var match = Regex.Match(response, @"\+COPS: \d,\d,""(.+)""");
                        if (match.Success)
                        {
                            var newOperator = match.Groups[1].Value;
                            if (newOperator != NetworkOperator)
                            {
                                NetworkOperator = newOperator;
                                OnNetworkStateChanged?.Invoke(this, new NetworkEventArgs(NetworkOperator, SignalStrength));
                                await _logger.LogEvent(ModemLogTypeEnum.Information, $"Network operator: {NetworkOperator}");
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error updating network operator: {ex.Message}");
            }
        }

        public async Task UpdateSignalStrength()
        {
            if (SimState == ModemSimStateEnum.NotInserted || SimState == ModemSimStateEnum.Error)
            {
                return;
            }

            try
            {
                var result = await _commandProcessor.SendCommand("AT+CSQ", null, null, 1000, true, true);

                if (result.success && result.response.Count > 0)
                {
                    string response = result.response[0];
                    if (response.Contains("+CSQ:"))
                    {
                        // Format: +CSQ: <rssi>,<ber>
                        var match = Regex.Match(response, @"\+CSQ: (\d+),");
                        if (match.Success)
                        {
                            var rssi = int.Parse(match.Groups[1].Value);
                            var newSignalStrength = CalculateSignalStrength(rssi);
                            if (newSignalStrength != SignalStrength)
                            {
                                SignalStrength = newSignalStrength;
                                OnNetworkStateChanged?.Invoke(this, new NetworkEventArgs(NetworkOperator, SignalStrength));

                                // if signal difference is plus or minux 10 only then log else there is a huge spam
                                // could just use rssi scaling for 1/2/3/4 bars representation as in phones
                                if (Math.Abs(newSignalStrength - SignalStrength) >= 10)
                                {
                                    await _logger.LogEvent(ModemLogTypeEnum.Information, $"Signal strength: {SignalStrength}%");
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error updating signal strength: {ex.Message}");
            }
        }

        private int CalculateSignalStrength(int rssi)
        {
            // Convert RSSI to percentage (0-31 scale to 0-100)
            if (rssi == 99) return 0; // 99 means no signal
            return Math.Min(100, rssi * 100 / 31);
        }

        public async Task UpdateSimStatus()
        {
            try
            {
                var result = await _commandProcessor.SendCommand("AT+CPIN?", null, null, 1000, true, true);

                if (result.response.Count > 0)
                {
                    var response = result.response[0];
                    var newStatus = ParseSimStatus(response);

                    if (newStatus != SimState)
                    {
                        SimState = newStatus;
                        await _logger.LogEvent(
                            ModemLogTypeEnum.Information,
                            $"SIM status: {Enum.GetName(SimState)}");
                    }
                }
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error updating SIM status: {ex.Message}");
                SimState = ModemSimStateEnum.Error;
            }
        }

        private ModemSimStateEnum ParseSimStatus(string response)
        {
            if (response.Contains("+CPIN: READY"))
                return ModemSimStateEnum.Ready;
            if (response.Contains("SIM PIN"))
                return ModemSimStateEnum.PinRequired;
            if (response.Contains("SIM PUK"))
                return ModemSimStateEnum.PukRequired;
            if (response.Contains("SIM not inserted"))
                return ModemSimStateEnum.NotInserted;
            return ModemSimStateEnum.Error;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _cts.Cancel();

                try
                {
                    _monitoringTask?.Wait(5000);
                }
                catch (OperationCanceledException) { /* ignore */ }

                try
                {
                    _cts.Dispose();
                }
                catch (ObjectDisposedException) { /* ignore */ }
            }
        }
    }
}
