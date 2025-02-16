using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace IqraCore.Entities.Modem
{
    public class ModemInformationData
    {
        public string Manufacturer { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string Revision { get; set; } = string.Empty;
        public string IMEI { get; set; } = string.Empty;
        public List<string> Capabilities { get; set; } = new List<string>();
    }
}
