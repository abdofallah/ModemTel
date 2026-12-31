using MTCore.Entities.Modem.Events;
using System.Text;

namespace MTInfrastructure.Helpers
{
    public class SmsPdu : SmsPart
    {
        public const string BasicTable =
            "@\u00A3$\u00A5\u00E8\u00E9\u00F9\u00EC\u00F2\u00C7\n\u00D8\u00F8\r\u00C5\u00E5" +
            "\u0394_\u03A6\u0393\u039B\u03A9\u03A0\u03A8\u03A3\u0398\u039E\u001B\u00C6\u00E6\u00DF\u00C9" +
            " !\"#\u00A4%&'()*+,-./0123456789:;<=>?" +
            "\u00A1ABCDEFGHIJKLMNOPQRSTUVWXYZ\u00C4\u00D6\u00D1\u00DC\u00A7" +
            "\u00BFabcdefghijklmnopqrstuvwxyz\u00E4\u00F6\u00F1\u00FC\u00E0";
        public const byte Escape = 0x1B;
        private const char Unreadable = '\uFFFD';

        public static readonly IReadOnlyDictionary<byte, char> ExtensionTable = new Dictionary<byte, char>
        {
            { 0x0A, '\f' }, { 0x14, '^' }, { 0x28, '{' }, { 0x29, '}' }, { 0x2F, '\\' },
            { 0x3C, '[' }, { 0x3D, '~' }, { 0x3E, ']' }, { 0x40, '|' }, { 0x65, '\u20AC' }
        };

        public DateTime? Timestamp { get; private set; } = null;

        public static SmsPdu? Read(string hex)
        {
            try
            {
                return ReadDeliver(Convert.FromHexString(hex.Trim()));
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or IndexOutOfRangeException)
            {
                return null;
            }
        }

        private static SmsPdu? ReadDeliver(byte[] data)
        {
            int index = 1 + data[0];
            byte first = data[index++];
            if ((first & 0x03) != 0) return null;

            int senderLength = data[index++];
            byte senderType = data[index++];
            var sender = data.AsSpan(index, (senderLength + 1) / 2).ToArray();
            index += sender.Length + 1;
            byte coding = data[index++];
            var timestamp = ReadTimestamp(data.AsSpan(index, 7));
            index += 7;
            int length = data[index++];
            var content = data.AsSpan(index).ToArray();

            var alphabet = GetAlphabet(coding);
            int expected = alphabet == Alphabet.Gsm7 ? (length * 7 + 7) / 8 : length;
            if (content.Length < expected) return null;
            content = content.AsSpan(0, expected).ToArray();

            var pdu = new SmsPdu { Sender = ReadSender(sender, senderLength, senderType), Timestamp = timestamp };
            int headerSize = (first & 0x40) == 0 ? 0 : content[0] + 1;
            if (headerSize > content.Length) return null;
            bool hasNationalTable = pdu.ReadHeader(content.AsSpan(0, headerSize));

            if (alphabet == Alphabet.Gsm7)
            {
                int headerSeptets = (headerSize * 8 + 6) / 7;
                pdu.Text = pdu.DecodeSeptets(Unpack(content, headerSeptets * 7, length - headerSeptets));
                pdu.HasUnreadableText |= hasNationalTable;
            }
            else if (alphabet == Alphabet.Ucs2)
            {
                pdu.Text = DecodeUcs2(content.AsSpan(headerSize));
                pdu.HasUnreadableText = (content.Length - headerSize) % 2 != 0;
            }
            else
            {
                pdu.Text = Encoding.Latin1.GetString(content, headerSize, content.Length - headerSize);
                pdu.HasUnreadableText = alphabet == Alphabet.Unknown || pdu.Text.Any(c => c > '~' || (c < ' ' && c is not ('\r' or '\n' or '\t')));
            }
            return pdu;
        }

        private static DateTime? ReadTimestamp(ReadOnlySpan<byte> data)
        {
            int Read(byte value) => (value & 0x0F) * 10 + (value >> 4);
            try
            {
                var local = new DateTime(2000 + Read(data[0]), Read(data[1]), Read(data[2]), Read(data[3]), Read(data[4]), Read(data[5]), DateTimeKind.Utc);
                int quarters = Read((byte)(data[6] & 0xF7));
                return local.AddMinutes((data[6] & 0x08) == 0 ? -15 * quarters : 15 * quarters);
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        private bool ReadHeader(ReadOnlySpan<byte> header)
        {
            bool hasNationalTable = false;
            int index = 1;
            while (index + 1 < header.Length)
            {
                byte type = header[index];
                int size = header[index + 1];
                if (index + 2 + size > header.Length) break;

                var value = header.Slice(index + 2, size);
                if (type == 0x00 && size == 3) SetPart(value[0], value[1], value[2], false);
                else if (type == 0x08 && size == 4) SetPart(value[0] << 8 | value[1], value[2], value[3], true);
                else if (type is 0x24 or 0x25) hasNationalTable = true;
                index += 2 + size;
            }
            return hasNationalTable;
        }

        private void SetPart(int reference, int count, int number, bool isLongReference)
        {
            if (count < 2 || number < 1 || number > count) return;
            Reference = reference;
            PartCount = count;
            PartNumber = number;
            IsLongReference = isLongReference;
        }

        private static string ReadSender(byte[] sender, int length, byte type)
        {
            int kind = type >> 4 & 7;
            if (kind == 5)
            {
                var name = Unpack(sender, 0, length * 4 / 7);
                bool isFilled = name.Length > 0 && name.Length % 8 == 0 && name[^1] == 0;
                return new SmsPdu().DecodeSeptets(isFilled ? name[..^1] : name).Trim();
            }

            var digits = new StringBuilder(kind == 1 ? "+" : string.Empty);
            for (int i = 0; i < length; i++)
            {
                int digit = i % 2 == 0 ? sender[i / 2] & 0x0F : sender[i / 2] >> 4;
                if (digit < 15) digits.Append("0123456789*#abc"[digit]);
            }
            return digits.ToString();
        }

        private static byte[] Unpack(byte[] data, int startBit, int count)
        {
            var septets = new byte[Math.Max(0, count)];
            for (int i = 0; i < septets.Length; i++)
            {
                int bit = startBit + i * 7;
                int value = data[bit / 8] >> bit % 8;
                if (bit % 8 > 1) value |= data[bit / 8 + 1] << 8 - bit % 8;
                septets[i] = (byte)(value & 0x7F);
            }
            return septets;
        }

        private string DecodeSeptets(byte[] septets)
        {
            var text = new StringBuilder();
            for (int i = 0; i < septets.Length; i++)
            {
                if (septets[i] != Escape)
                {
                    text.Append(BasicTable[septets[i]]);
                    continue;
                }

                if (i + 1 < septets.Length && ExtensionTable.TryGetValue(septets[i + 1], out char character))
                {
                    text.Append(character);
                }
                else
                {
                    text.Append(Unreadable);
                    HasUnreadableText = true;
                }
                i++;
            }
            return text.ToString();
        }

        private static string DecodeUcs2(ReadOnlySpan<byte> data)
        {
            var text = new StringBuilder(data.Length / 2);
            for (int i = 0; i + 1 < data.Length; i += 2) text.Append((char)(data[i] << 8 | data[i + 1]));
            return text.ToString();
        }

        private static Alphabet GetAlphabet(byte coding)
        {
            if (coding < 0x80)
            {
                if ((coding & 0x20) != 0) return Alphabet.Unknown;
                return (coding >> 2 & 3) switch { 1 => Alphabet.EightBit, 2 => Alphabet.Ucs2, _ => Alphabet.Gsm7 };
            }
            if (coding >> 4 == 0x0E) return Alphabet.Ucs2;
            return coding >> 4 == 0x0F && (coding & 0x04) != 0 ? Alphabet.EightBit : Alphabet.Gsm7;
        }

        private enum Alphabet { Gsm7, EightBit, Ucs2, Unknown }
    }
}