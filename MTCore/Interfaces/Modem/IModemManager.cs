using MTCore.Entities.Enums;
using MTCore.Entities.Helpers;
using MTCore.Entities.Modem.Events;
using MTCore.Entities.Modem.Log;
using MTCore.Entities.Modem.Manager;
using MTCore.Entities.Modem;
using MTCore.Models.Modem;
using System.Collections.Concurrent;

namespace MTCore.Interfaces.Modem
{
    public interface IModemManager : IDisposable
    {
        // Properties
        string IMEI { get; }
        ModemStateEnum State { get; }
        ModemSimStateEnum SimState { get; }
        string NetworkOperator { get; }
        int SignalStrength { get; }
        bool IsInCall { get; }
        bool IsAudioEnabled { get; } 
        int AudioSampleRate { get; }
        int AudioBitsPerSample { get; }
        int AudioChannels { get; }
        bool IsInitialized { get; }
        VoiceHelperStateEnum VoiceHelperState { get; }
        KeyPressesModel KeyPresses { get; }
        ModemTypeEnum ModemType { get; }
        bool IsSmsFormatRefused { get; }
        bool IsUssdSessionActive { get; }
        bool IsUssdReplyExpected { get; }
        ModemInformationData Information { get; }
        (string Number, DateTime Since)? RingingIncomingCall { get; }

        // Events
        event EventHandler<CallEventArgs>? OnIncomingCall;
        event EventHandler<CallEventArgs>? OnCallAnswered;
        event EventHandler<CallEventArgs>? OnCallEnded;
        event EventHandler<CallEventArgs>? OnCallMissed;
        event EventHandler<CallEventArgs>? OnCallBusy;
        event EventHandler<MessageEventArgs>? OnIncomingMessage;
        event EventHandler<SmsPart>? OnSmsPartReceived;
        ConcurrentQueue<object> EarlySms { get; set; }
        event EventHandler<ModemStateEventArgs>? OnStateChanged;
        event EventHandler<NetworkEventArgs>? OnNetworkStateChanged;
        event EventHandler<AudioDataEventArgs>? OnAudioDataReceived;
        event EventHandler<AudioDataEventArgs>? OnAppAudioSent;
        event EventHandler? OnAppAudioCleared;
        event EventHandler<string>? OnCallWarning;
        event EventHandler<DtmfEventArgs>? OnDtmfReceived;
        event EventHandler<UssdEventArgs>? OnUssdResponse;

        Func<IModemManager, Task>? BeforeReady { get; set; }

        // Core Methods
        Task<bool> InitializeAsync(bool setInitalizeSuccessStatus);
        Task LogEvent(ModemLogTypeEnum type, string message, ModemATCommandData? relatedCommand = null, bool isUserGenerated = false);
        Task<bool> UpdateModemInformationAsync(bool disableLogging = true);
        void SetModemLogger(IModemLogger modemLogger);

        // Call Management
        Task<CallStartResultEnum> MakeCallAsync(string phoneNumber);
        Task<CallAnswerResultEnum> AnswerCallAsync();
        Task<bool> EndActiveCallAsync(bool disableEndCallEventForNext = false); 
        Task<bool> EndRingingCallsAsync(bool disableMissCallEventForNext = false);

        // SMS Management
        Task<FunctionReturnResult<int>> SendMessageAsync(string phoneNumber, string message);
        Task<List<ModemSmsData>> ReadMessagesAsync(bool unreadOnly = false);
        Task<bool> DeleteMessageAsync(int index);
        void ReportJoinedMessage(MessageEventArgs message);
        Task<bool> DeleteAllMessagesAsync();

        // Audio Management
        Task<bool> StartAudioStreamAsync();
        Task<bool> StopAudioStreamAsync(); 
        Task<FunctionReturnResult> SendAudioDataAsync(byte[] data);
        Task<bool> SetAudioVolumeAsync(int volume);
        Task<bool> ClearBufferedAudioAsync();

        // DTMF Management
        Task<bool> SendDtmfAsync(string digits);

        // USSD Management
        Task<(bool success, List<string>? response)> SendUssdCodeAsync(string code, string commandSource = "system");
        Task<bool> CancelUssdSessionAsync();

        // General Control & Diagnostics
        Task<(bool success, List<string> response)> SendCommandAsync(
            string command,
            uint timeout = 1000,
            bool isMultiLine = false,
            bool disableLogging = false,
            string commandSource = "user");
        Task<bool> EnableAsync();
        Task<bool> DisableAsync();
        Task<bool> RestartAsync();
    }
}
