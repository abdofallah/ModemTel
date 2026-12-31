namespace MTInfrastructure.Helpers
{
    public record SmsSubmitPdu(string Hex, int Length)
    {
        private static readonly Dictionary<char, byte> ExtensionCodes = SmsPdu.ExtensionTable.ToDictionary(e => e.Value, e => e.Key);

        public static List<SmsSubmitPdu> Create(string number, string text, byte reference)
        {
            var parts = SmsParts.Split(text);
            if (parts.Count > 255) throw new ArgumentException("The text is too long", nameof(text));

            bool isGsm = SmsParts.IsGsm(text);
            return parts.Select((part, index) =>
            {
                byte[] header = parts.Count == 1 ? Array.Empty<byte>() : new byte[] { 5, 0, 3, reference, (byte)parts.Count, (byte)(index + 1) };
                return Create(number, part, isGsm, header);
            }).ToList();
        }

        private static SmsSubmitPdu Create(string number, string text, bool isGsm, byte[] header)
        {
            string digits = number.TrimStart('+');
            var pdu = new List<byte> { (byte)(header.Length == 0 ? 0x01 : 0x41), 0, (byte)digits.Length, (byte)(number.StartsWith('+') ? 0x91 : 0x81) };
            for (int i = 0; i < digits.Length; i += 2)
            {
                int high = i + 1 < digits.Length ? digits[i + 1] - '0' : 0x0F;
                pdu.Add((byte)(high << 4 | digits[i] - '0'));
            }
            pdu.Add(0);
            pdu.Add((byte)(isGsm ? 0x00 : 0x08));

            if (isGsm)
            {
                var septets = GetSeptets(text);
                int headerSeptets = (header.Length * 8 + 6) / 7;
                pdu.Add((byte)(headerSeptets + septets.Count));
                pdu.AddRange(Pack(header, headerSeptets, septets));
            }
            else
            {
                pdu.Add((byte)(header.Length + text.Length * 2));
                pdu.AddRange(header);
                foreach (char c in text)
                {
                    pdu.Add((byte)(c >> 8));
                    pdu.Add((byte)c);
                }
            }
            return new SmsSubmitPdu("00" + Convert.ToHexString(pdu.ToArray()), pdu.Count);
        }

        private static List<byte> GetSeptets(string text)
        {
            var septets = new List<byte>(text.Length);
            foreach (char c in text)
            {
                if (ExtensionCodes.TryGetValue(c, out byte code))
                {
                    septets.Add(SmsPdu.Escape);
                    septets.Add(code);
                }
                else
                {
                    septets.Add((byte)SmsPdu.BasicTable.IndexOf(c));
                }
            }
            return septets;
        }

        private static byte[] Pack(byte[] header, int headerSeptets, List<byte> septets)
        {
            var data = new byte[((headerSeptets + septets.Count) * 7 + 7) / 8];
            header.CopyTo(data, 0);
            for (int i = 0; i < septets.Count; i++)
            {
                int bit = (headerSeptets + i) * 7;
                data[bit / 8] |= (byte)(septets[i] << bit % 8);
                if (bit % 8 > 1) data[bit / 8 + 1] |= (byte)(septets[i] >> 8 - bit % 8);
            }
            return data;
        }
    }
}