using System.Globalization;
using System.Text;

namespace MTInfrastructure.Helpers
{
    public static class Ucs2Hex
    {
        public static bool TryDecode(string hex, out string text)
        {
            text = string.Empty;
            if (hex.Length == 0 || hex.Length % 4 != 0 || !hex.All(char.IsAsciiHexDigit)) return false;

            var decoded = new StringBuilder(hex.Length / 4);
            for (int i = 0; i < hex.Length; i += 4)
            {
                decoded.Append((char)ushort.Parse(hex.AsSpan(i, 4), NumberStyles.HexNumber));
            }
            text = decoded.ToString();
            return true;
        }
    }
}
