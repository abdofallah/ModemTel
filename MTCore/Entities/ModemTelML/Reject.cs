using System.Xml.Serialization;

namespace MTCore.Entities.ModemTelML
{
    public class Reject : VerbBase
    {
        [XmlAttribute("reason")]
        public RejectReason Reason { get; set; } // "busy" or "rejected"

        public Reject()
        {
            Reason = RejectReason.Rejected; // Default
        }
    }

    public enum RejectReason
    {
        [XmlEnum("busy")]
        Busy,

        [XmlEnum("rejected")]
        Rejected
    }

}
