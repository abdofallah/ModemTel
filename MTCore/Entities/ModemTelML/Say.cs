using System.Xml.Serialization;

namespace MTCore.Entities.ModemTelML
{
    public class Say : VerbBase
    {
        [XmlAttribute("voice")]
        public string? Voice { get; set; }

        [XmlAttribute("language")]
        public string? Language { get; set; }

        [XmlAttribute("loop")]
        public int Loop { get; set; }

        [XmlText]
        public string Text { get; set; } = string.Empty;

        public Say()
        {
            Loop = 1;
        }
    }
}
