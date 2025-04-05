using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MTInfrastructure.Managers.Modem.Simcom7600
{
    public class Simcom7600SmsManager
    {
        private readonly ModemLogger _logger;
        private readonly Simcom7600CommandProcessor _commandProcessor;
        private readonly Simcom7600StateManager _stateManager;

        public Simcom7600SmsManager(
            ModemLogger logger,
            Simcom7600CommandProcessor commandProcessor,
            Simcom7600StateManager stateManager)
        {
            _logger = logger;
            _commandProcessor = commandProcessor;
            _stateManager = stateManager;

            // Subscribe to command processor events
            _commandProcessor.OnIncomingMessage += (sender, args) =>
            {
                OnIncomingMessage?.Invoke(this, args);
            };
        }

        // Events
        public event EventHandler<MTCore.Entities.Modem.Events.MessageEventArgs>? OnIncomingMessage;

        public async Task<bool> SendMessage(string phoneNumber, string message)
        {
            if (_stateManager.State != ModemStateEnum.Ready)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Warning, "Cannot send SMS: Modem not ready");
                return false;
            }

            try
            {
                // Create a transaction for SMS sending
                var transaction = _commandProcessor.CreateTransaction("SendSMS")
                    .AddCommand(_commandProcessor.CreateCommand("AT+CMGF=1")) // Set SMS text mode
                    .AddCommand(_commandProcessor.CreateCommand($"AT+CMGS=\"{phoneNumber}\"", timeout: 5000)); // Initiate SMS sending

                var result = await _commandProcessor.ExecuteTransaction(transaction);

                if (!result.success)
                {
                    await _logger.LogEvent(ModemLogTypeEnum.Error, "Failed to initiate SMS sending");
                    return false;
                }

                // Now send the message content with Ctrl+Z
                _commandProcessor.WriteToSerialPort(message + "\x1A");

                // Wait for response
                await Task.Delay(5000); // Allow time for SMS to be sent

                await _logger.LogEvent(ModemLogTypeEnum.Information, $"SMS sent to {phoneNumber}");
                return true;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error sending SMS to {phoneNumber}: {ex.Message}");
                return false;
            }
        }

        public async Task<List<ModemSmsData>> ReadMessages(bool unreadOnly = false)
        {
            var messages = new List<ModemSmsData>();

            try
            {
                // Set SMS text mode
                if (!(await _commandProcessor.SendCommand("AT+CMGF=1")).success)
                {
                    await _logger.LogEvent(ModemLogTypeEnum.Error, "Failed to set SMS text mode");
                    return messages;
                }

                // Read messages
                var command = unreadOnly ? "AT+CMGL=\"REC UNREAD\"" : "AT+CMGL=\"ALL\"";
                var result = await _commandProcessor.SendCommand(command, null, null, 10000, true);

                if (result.success && result.response.Count > 0)
                {
                    messages.AddRange(await ParseSmsResponse(result.response[0]));
                }

                return messages;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error reading SMS messages: {ex.Message}");
                return messages;
            }
        }

        public async Task<bool> DeleteMessage(int index)
        {
            try
            {
                var success = (await _commandProcessor.SendCommand($"AT+CMGD={index}")).success;
                if (success)
                {
                    await _logger.LogEvent(ModemLogTypeEnum.Information, $"Deleted SMS at index {index}");
                }
                return success;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error deleting SMS at index {index}: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> DeleteAllMessages()
        {
            try
            {
                // Delete all messages (1,4 means delete all messages)
                var success = (await _commandProcessor.SendCommand("AT+CMGD=1,4")).success;
                if (success)
                {
                    await _logger.LogEvent(ModemLogTypeEnum.Information, "Deleted all SMS messages");
                }
                return success;
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error deleting all SMS messages: {ex.Message}");
                return false;
            }
        }

        private async Task<List<ModemSmsData>> ParseSmsResponse(string response)
        {
            var messages = new List<ModemSmsData>();
            var lines = response.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

            ModemSmsData? currentMessage = null;

            foreach (var line in lines)
            {
                if (line.StartsWith("+CMGL:"))
                {
                    // New message header
                    currentMessage = await ParseSmsHeader(line);
                    if (currentMessage != null)
                    {
                        messages.Add(currentMessage);
                    }
                }
                else if (currentMessage != null && !line.Contains("OK"))
                {
                    // Message content
                    currentMessage.Message = line.Trim();
                }
            }

            return messages;
        }

        private async Task<ModemSmsData?> ParseSmsHeader(string header)
        {
            try
            {
                var parts = header.Split(',');
                if (parts.Length >= 5)
                {
                    var index = int.Parse(parts[0].Replace("+CMGL:", "").Trim());
                    var status = parts[1].Trim('"');
                    var phoneNumber = parts[2].Trim('"');
                    var timestamp = ParseSmsTimestamp(parts[4] + "," + parts[5].TrimEnd('"'));

                    return new ModemSmsData
                    {
                        Index = index,
                        PhoneNumber = phoneNumber,
                        Timestamp = timestamp,
                        IsRead = status != "REC UNREAD"
                    };
                }
            }
            catch (Exception ex)
            {
                await _logger.LogEvent(ModemLogTypeEnum.Error, $"Error parsing SMS header: {ex.Message}");
            }
            return null;
        }

        private DateTime ParseSmsTimestamp(string timestamp)
        {
            try
            {
                var parts = timestamp.Split(',');
                var date = parts[0].Trim('"');
                var time = parts[1].Split('+')[0];

                return DateTime.ParseExact(
                    $"{date} {time}",
                    "yy/MM/dd HH:mm:ss",
                    CultureInfo.InvariantCulture
                );
            }
            catch
            {
                return DateTime.UtcNow;
            }
        }
    }
}
