namespace IqraCore.Entities.Modem.Manager
{
    public class ModemSettings
    {
        public string ParentPort { get; set; } = string.Empty;
        public string AtPort { get; set; } = string.Empty;
        public string AudioPort { get; set; } = string.Empty;
        public uint CommandTimeoutMs { get; set; } = 1000;
        public uint AudioReadBufferSize { get; set; } = 4096;
        public uint AudioWriteBufferSize { get; set; } = 4096;
        public int AudioSampleRate { get; set; } = 16000;
        public int AudioBitsPerSample { get; set; } = 16;
        public int AudioChannels { get; set; } = 1;
        public int MonitoringIntervalMs { get; set; } = 1000;
        public int CommandRetryCount { get; set; } = 3;
    }
}
