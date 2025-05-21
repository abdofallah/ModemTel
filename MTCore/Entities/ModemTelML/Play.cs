using System.Xml.Serialization;

namespace MTCore.Entities.ModemTelML
{
    public class Play : VerbBase
    {
        [XmlAttribute("loop")]
        public int Loop { get; set; } // 0 for infinite, 1 (default) for once, N for N times

        [XmlText]
        public string Url { get; set; } = string.Empty; // URL of the audio file

        public Play()
        {
            Loop = 1; // Default to play once
        }
    }
}
