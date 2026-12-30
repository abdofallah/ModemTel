namespace MTCore.Entities.Modem.Manager
{
    public class ModemSettings
    {
        // Port Information (May become part of DetectedModemHardwareInfo mostly)
        public string ParentPort { get; set; } = string.Empty; // Unique identifier for the hardaware device
        public string AtPort { get; set; } = string.Empty;     // Serial port for AT commands
        public string? AudioPort { get; set; } // Serial port for audio (Simcom style) - Nullable now

        // Communication Timeouts & Buffers
        public uint CommandTimeoutMs { get; set; } = 1000;    // Default timeout for most AT commands
        public uint AudioReadBufferSize { get; set; } = 4096; // Buffer size for reading audio data (if applicable)

        // Audio Configuration (Defaults, might be overridden by specific modem caps)
        public int AudioSampleRate { get; set; } = 8000;  // Defaulting to 8kHz as it's more common base
        public int AudioBitsPerSample { get; set; } = 16; // Common standard
        public int AudioChannels { get; set; } = 1;      // Mono is typical for modem calls

        // Monitoring & Behavior
        public int MonitoringIntervalMs { get; set; } = 3000; // Interval for status checks (SIM, Signal, etc.)
        public int UssdNetworkTimeoutMs { get; set; } = 60000;
        public int UssdUserTimeoutMs { get; set; } = 180000;
        public uint AnswerTimeoutMs { get; set; } = 10000;
        public int RingWaitMs { get; set; } = 3000;
        public uint DialTimeoutMs { get; set; } = 5000;
        public uint SmsConfirmationTimeoutMs { get; set; } = 60000;
        public int CommandRetryCount { get; set; } = 2;       // Default retry count for failed commands (optional usage)
        public int IncomingCallTimeoutSec { get; set; } = 60; // Seconds before considering an unanswered incoming call missed
        public int OutgoingCallTimeoutSec { get; set; } = 90; // Seconds before considering an unanswered outgoing call failed
    }
}
