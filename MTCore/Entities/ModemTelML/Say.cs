using System.Xml.Serialization;

namespace MTCore.Entities.ModemTelML
{
    public class Say : VerbBase
    {
        [XmlAttribute("voice")]
        public string Voice { get; set; } = string.Empty;

        [XmlAttribute("language")]
        public string Language { get; set; } = string.Empty;

        [XmlAttribute("loop")]
        public int Loop { get; set; } = 1;

        [XmlText]
        public string Text { get; set; } = string.Empty;
    }
}
