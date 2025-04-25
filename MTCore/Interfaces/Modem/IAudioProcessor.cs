using MTCore.Entities.Helpers;
using MTCore.Entities.Modem.Events;

namespace MTCore.Interfaces.Modem
{
    public interface IAudioProcessor : IDisposable
    {
        bool IsAudioEnabled { get; }
        bool IsAudioPathActive { get; } // Indicates if the OS/Hardware path is ready/open
        int AudioSampleRate { get; }
        int AudioBitsPerSample { get; }
        int AudioChannels { get; }

        event EventHandler<AudioDataEventArgs>? OnAudioDataReceived; // Data FROM modem TO application

        Task<bool> InitializeAudioAsync();
        void SetModemLogger(IModemLogger modemLogger);
        Task<bool> StartAudioProcessingAsync(); // Start OS/Hardware capture/playback paths
        Task<bool> StopAudioProcessingAsync();    // Stop OS/Hardware capture/playback paths
        Task<FunctionReturnResult> SendAudioDataAsync(byte[] data); // Data FROM application TO modem
        Task<bool> SetAudioVolumeAsync(int volume); // 0-100
    }
}
