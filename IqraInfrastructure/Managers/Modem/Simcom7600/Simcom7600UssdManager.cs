using IqraCore.Entities.Modem.Log;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace IqraInfrastructure.Managers.Modem.Simcom7600
{
    public class Simcom7600UssdManager
    {
        private readonly ModemLogger _logger;
        private readonly Simcom7600CommandProcessor _commandProcessor;
        private bool _isUssdSessionActive;

        public Simcom7600UssdManager(
            ModemLogger logger,
            Simcom7600CommandProcessor commandProcessor)
        {
            _logger = logger;
            _commandProcessor = commandProcessor;

            // Subscribe to command processor events for USSD responses
            _commandProcessor.OnUssdResponse += (sender, args) =>
            {
                _isUssdSessionActive = false;
                OnUssdResponse?.Invoke(this, args);
            };
        }

        // Events
        public event EventHandler<IqraCore.Entities.Modem.Events.UssdEventArgs>? OnUssdResponse;

        // Properties
        public bool IsUssdSessionActive => _isUssdSessionActive;

        public async Task<(bool success, List<string>? response)> SendUssdCode(string code, string commandSource = "system")
        {
            if (_isUssdSessionActive)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Warning, "Cannot send USSD code: Session already active");
                return (false, null);
            }

            try
            {
                // Create a transaction for USSD
                var transaction = _commandProcessor.CreateTransaction("SendUSSD")
                    .AddCommand("AT+CSCS=\"GSM\"") // Set GSM character set
                    .AddCommand($"AT+CUSD=1,\"{code}\",15", 30000, true, false, commandSource, true); // Send USSD code

                var result = await _commandProcessor.ExecuteTransaction(transaction);

                if (result.success)
                {
                    _isUssdSessionActive = true;
                    await _logger.LogEvent(ModemLogTypeEnum.Information, $"USSD code sent: {code}");

                    // Check for immediate response in the last command's response
                    var lastResponse = result.responses.LastOrDefault();
                    if (lastResponse != null && lastResponse.Any(r => r.Contains("+CUSD:")))
                    {
                        var responseStr = lastResponse.First(r => r.Contains("+CUSD:"));
                        var match = new System.Text.RegularExpressions.Regex(@"\+CUSD: \d,""([^""]+)""").Match(responseStr);
                        if (match.Success)
                        {
                            _isUssdSessionActive = false;
                            return (true, new List<string> { match.Groups[1].Value });
                        }
                    }

                    return (true, new List<string>()); // Success but waiting for response event
                }
                return (false, null);
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error sending USSD code {code}: {ex.Message}");
                return (false, null);
            }
        }

        public async Task<bool> CancelUssdSession()
        {
            if (!_isUssdSessionActive)
                return true;

            try
            {
                var success = (await _commandProcessor.SendCommand("AT+CUSD=2")).success;
                if (success)
                {
                    _isUssdSessionActive = false;
                    await _logger.LogEvent(ModemLogTypeEnum.Information, "USSD session cancelled");
                }
                return success;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error cancelling USSD session: {ex.Message}");
                return false;
            }
        }
    }
}
