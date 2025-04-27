namespace MTCore.Entities.Modem.Quectel
{
    public class QuectelUacInfo
    {
        public string UsbHardwareId { get; set; } = string.Empty;

        // Windows
        public string SpeakerDeviceId { get; set; } = string.Empty;
        public string MicrophoneDeviceId { get; set; } = string.Empty;

        // Linux
        public int AlsaCardIndex { get; set; } = -1;
    }
}
