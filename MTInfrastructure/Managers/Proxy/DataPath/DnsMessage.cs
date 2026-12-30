using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace MTInfrastructure.Managers.Proxy.DataPath
{
    public class DnsReply
    {
        public int ResponseCode { get; set; } = 0;
        public bool IsTruncated { get; set; } = false;
        public List<IPAddress> Addresses { get; set; } = new List<IPAddress>();
    }

    public static class DnsMessage
    {
        public const ushort TypeA = 1;
        public const ushort TypeAaaa = 28;
        private const ushort TypeCname = 5;
        private const ushort ClassInternet = 1;
        private const int HeaderLength = 12;

        public static byte[] CreateQuery(ushort id, string name, ushort type)
        {
            var message = new List<byte>(HeaderLength + name.Length + 6) { (byte)(id >> 8), (byte)id, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (string label in name.TrimEnd('.').Split('.'))
            {
                message.Add((byte)label.Length);
                message.AddRange(Encoding.ASCII.GetBytes(label));
            }
            message.AddRange(new byte[] { 0, (byte)(type >> 8), (byte)type, 0, (byte)ClassInternet });
            return message.ToArray();
        }

        public static DnsReply? ParseReply(ReadOnlySpan<byte> message, ushort id, string name, ushort type)
        {
            if (message.Length < HeaderLength) return null;
            if (ReadUInt16(message, 0) != id || (message[2] & 0x80) == 0 || ReadUInt16(message, 4) != 1) return null;

            string expected = name.TrimEnd('.');
            int offset = HeaderLength;
            if (!TryReadName(message, ref offset, out string question) || offset + 4 > message.Length) return null;
            if (!question.Equals(expected, StringComparison.OrdinalIgnoreCase)) return null;
            if (ReadUInt16(message, offset) != type || ReadUInt16(message, offset + 2) != ClassInternet) return null;
            offset += 4;

            var reply = new DnsReply { ResponseCode = message[3] & 0x0F, IsTruncated = (message[2] & 0x02) != 0 };
            if (reply.IsTruncated) return reply;

            var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var addresses = new List<(string Name, IPAddress Address)>();
            int answers = ReadUInt16(message, 6);
            for (int i = 0; i < answers; i++)
            {
                if (!TryReadName(message, ref offset, out string owner) || offset + 10 > message.Length) return null;
                ushort recordType = ReadUInt16(message, offset);
                ushort recordClass = ReadUInt16(message, offset + 2);
                int length = ReadUInt16(message, offset + 8);
                offset += 10;
                if (offset + length > message.Length) return null;

                if (recordClass == ClassInternet)
                {
                    if (recordType == TypeCname)
                    {
                        int aliasOffset = offset;
                        if (!TryReadName(message, ref aliasOffset, out string alias)) return null;
                        aliases[owner] = alias;
                    }
                    else if (recordType == type && length == (type == TypeA ? 4 : 16))
                    {
                        addresses.Add((owner, new IPAddress(message.Slice(offset, length))));
                    }
                }
                offset += length;
            }

            string current = expected;
            for (int i = 0; i <= aliases.Count; i++)
            {
                reply.Addresses.AddRange(addresses.Where(a => a.Name.Equals(current, StringComparison.OrdinalIgnoreCase)).Select(a => a.Address));
                if (reply.Addresses.Count > 0 || !aliases.TryGetValue(current, out string? next)) break;
                current = next;
            }
            return reply;
        }

        private static bool TryReadName(ReadOnlySpan<byte> message, ref int offset, out string name)
        {
            name = string.Empty;
            var labels = new List<string>();
            int position = offset;
            bool hasJumped = false;
            int length = 0;

            for (int steps = 0; steps < 128; steps++)
            {
                if (position >= message.Length) return false;
                int size = message[position];
                if (size == 0)
                {
                    if (!hasJumped) offset = position + 1;
                    name = string.Join('.', labels);
                    return true;
                }
                if ((size & 0xC0) == 0xC0)
                {
                    if (position + 1 >= message.Length) return false;
                    if (!hasJumped) offset = position + 2;
                    hasJumped = true;
                    position = ((size & 0x3F) << 8) | message[position + 1];
                    continue;
                }
                if ((size & 0xC0) != 0 || position + 1 + size > message.Length) return false;

                length += size + 1;
                if (length > 255) return false;
                labels.Add(Encoding.Latin1.GetString(message.Slice(position + 1, size)));
                position += size + 1;
            }
            return false;
        }

        private static ushort ReadUInt16(ReadOnlySpan<byte> message, int offset)
        {
            return BinaryPrimitives.ReadUInt16BigEndian(message.Slice(offset, 2));
        }
    }
}
