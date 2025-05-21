using System.Xml.Serialization;
using System;

namespace MTCore.Entities.ModemTelML
{
    [XmlRoot("Response")]
    public class Response
    {
        [XmlElement(typeof(Say))]
        [XmlElement(typeof(Play))]
        [XmlElement(typeof(Connect))]
        [XmlElement(typeof(Reject))]
        [XmlElement(typeof(Hangup))]
        [XmlElement(typeof(Redirect))]
        public List<VerbBase> Verbs { get; set; }

        public Response()
        {
            Verbs = new List<VerbBase>();
        }
    }
}
