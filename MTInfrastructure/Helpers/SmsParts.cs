namespace MTInfrastructure.Helpers
{
    public static class SmsParts
    {
        private const int SingleGsm = 160;
        private const int PartGsm = 153;
        private const int SingleUcs2 = 70;
        private const int PartUcs2 = 67;

        public static int Count(string text) => Split(Clean(text)).Count;

        public static string Clean(string? text)
        {
            string lines = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Replace('\t', ' ');
            return string.Concat(lines.Where(c => !char.IsControl(c) || c == '\n'));
        }

        public static bool IsGsm(string text) => text.All(c => GetSize(c) > 0);

        public static List<string> Split(string text)
        {
            bool isGsm = IsGsm(text);
            int length = isGsm ? text.Sum(GetSize) : text.Length;
            if (length <= (isGsm ? SingleGsm : SingleUcs2)) return new List<string> { text };

            var parts = new List<string>();
            int limit = isGsm ? PartGsm : PartUcs2;
            int start = 0;
            int size = 0;
            for (int i = 0; i < text.Length; i++)
            {
                bool isPair = !isGsm && char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
                int added = isGsm ? GetSize(text[i]) : isPair ? 2 : 1;
                if (size + added > limit)
                {
                    parts.Add(text.Substring(start, i - start));
                    start = i;
                    size = 0;
                }
                size += added;
                if (isPair) i++;
            }
            parts.Add(text.Substring(start));
            return parts;
        }

        private static int GetSize(char c)
        {
            if (c != (char)SmsPdu.Escape && SmsPdu.BasicTable.Contains(c)) return 1;
            return SmsPdu.ExtensionTable.Values.Contains(c) ? 2 : 0;
        }
    }
}