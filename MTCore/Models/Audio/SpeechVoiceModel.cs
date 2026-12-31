namespace MTCore.Models.Audio
{
    public class SpeechVoiceModel
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Language { get; set; } = string.Empty;
        public string Quality { get; set; } = string.Empty;
        public bool IsDefault { get; set; }
    }
}
