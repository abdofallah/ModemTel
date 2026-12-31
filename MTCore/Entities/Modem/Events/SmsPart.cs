namespace MTCore.Entities.Modem.Events
{
    public class SmsPart
    {
        public string Sender { get; protected set; } = string.Empty;
        public string Text { get; protected set; } = string.Empty;
        public bool HasUnreadableText { get; protected set; } = false;
        public int? Reference { get; protected set; } = null;
        public bool IsLongReference { get; protected set; } = false;
        public int PartCount { get; protected set; } = 1;
        public int PartNumber { get; protected set; } = 1;
    }
}