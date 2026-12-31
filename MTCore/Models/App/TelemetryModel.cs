namespace MTCore.Models.App
{
    public class TelemetryModel
    {
        public bool IsEnabled { get; set; }
        public bool IsAvailable { get; set; }
        public List<string> Sent { get; set; } = new List<string>();
        public List<string> NeverSent { get; set; } = new List<string>();
    }

    public class TelemetrySaveModel
    {
        public bool? IsEnabled { get; set; }
    }
}
