using MTCore.Entities.Modem.Events;
using MTCore.Entities.Modem.Manager;

namespace MTCore.Interfaces.Modem
{
    public interface ICommandProcessor : IDisposable
    {
        bool IsPortOpen { get; }

        event EventHandler<CallEventArgs>? OnIncomingCall;
        event EventHandler<MessageEventArgs>? OnIncomingMessage;
        event EventHandler<DtmfEventArgs>? OnDtmfReceived;
        event EventHandler<UssdEventArgs>? OnUssdResponse;
        event EventHandler<NetworkEventArgs>? OnNetworkStateChanged;
        event EventHandler<object?>? OnVoiceCallBeginRecieved;
        event EventHandler<object?>? OnVoiceCallEndRecieved;

        Task<bool> OpenPortAsync();
        void ClosePort();
        void Start();
        Task<(bool success, List<string> response)> SendCommandAsync(
            string command,
            List<string>? successResponses = null,
            List<string>? failureResponses = null,
            uint timeout = 1000,
            bool isMultiLine = false,
            bool disableLogging = false,
            string commandSource = "system");

        ModemATCommandData CreateCommand(
            string command,
            List<string>? successResponses = null,
            List<string>? failureResponses = null,
            uint timeout = 1000,
            bool isMultiLine = false,
            bool disableLogging = false,
            string commandSource = "system");

        Task<(bool success, List<List<string>> responses)> ExecuteTransactionAsync(ModemCommandTransaction transaction);
        ModemCommandTransaction CreateTransaction(string name);
        bool WriteToSerialPort(string data);
        void SetModemLogger(IModemLogger modemLogger);
    }
}