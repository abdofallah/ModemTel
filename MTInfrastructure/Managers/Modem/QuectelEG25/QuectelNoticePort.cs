using MTCore.Entities.Modem.Log;
using MTCore.Interfaces.Modem;
using System.Text.RegularExpressions;

namespace MTInfrastructure.Managers.Modem.Quectel
{
    public static class QuectelNoticePort
    {
        private const string ReadCommand = "AT+QURCCFG=\"urcport\"";
        private const string SetCommand = "AT+QURCCFG=\"urcport\",\"all\"";

        public static async Task EnsureAllPorts(ICommandProcessor commandProcessor, Func<ModemLogTypeEnum, string, Task> log)
        {
            var (_, response) = await commandProcessor.SendCommandAsync(ReadCommand, isMultiLine: true, disableLogging: true);
            string? port = response.Select(line => Regex.Match(line, "\\+QURCCFG:\\s*\"urcport\",\"([^\"]+)\"")).FirstOrDefault(m => m.Success)?.Groups[1].Value;
            if (port == "all") return;

            var (isSet, _) = await commandProcessor.SendCommandAsync(SetCommand, disableLogging: true);
            await log(
                isSet ? ModemLogTypeEnum.Information : ModemLogTypeEnum.Warning,
                isSet
                    ? $"The modem now sends its notices to all ports. Before: {port ?? "unknown"}."
                    : $"The modem could not be set to send its notices to all ports. Now: {port ?? "unknown"}. Calls are still found by asking the modem.");
        }
    }
}
