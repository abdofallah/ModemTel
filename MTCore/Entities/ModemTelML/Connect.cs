using System.Xml.Serialization;

namespace MTCore.Entities.ModemTelML
{
    public class Connect : VerbBase
    {
        [XmlElement("Stream")]
        public Stream? Stream { get; set; }
    }

    public class Stream
    {
        [XmlAttribute("url")]
        public string Url { get; set; } = string.Empty;

        [XmlAttribute("token")]
        public string? Token { get; set; }
    }
}
