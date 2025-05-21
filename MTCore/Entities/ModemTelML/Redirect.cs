using System.Xml.Serialization;

namespace MTCore.Entities.ModemTelML
{
    public class Redirect : VerbBase
    {
        [XmlText]
        public string Url { get; set; } = string.Empty;
    }
}
