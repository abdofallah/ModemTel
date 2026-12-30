namespace MTInfrastructure.Helpers
{
    public static class SmsParts
    {
        private const string Basic = "@\u00A3$\u00A5\u00E8\u00E9\u00F9\u00EC\u00F2\u00C7\n\u00D8\u00F8\r\u00C5\u00E5\u0394_\u03A6\u0393\u039B\u03A9\u03A0\u03A8\u03A3\u0398\u039E\u00C6\u00E6\u00DF\u00C9 !\"#\u00A4%&'()*+,-./0123456789:;<=>?\u00A1ABCDEFGHIJKLMNOPQRSTUVWXYZ\u00C4\u00D6\u00D1\u00DC\u00A7\u00BFabcdefghijklmnopqrstuvwxyz\u00E4\u00F6\u00F1\u00FC\u00E0";
        private const string Extended = "^{}\\[~]|\u20AC\f";

        public static int Count(string text)
        {
            if (text.All(c => Basic.Contains(c) || Extended.Contains(c)))
            {
                int length = text.Length + text.Count(c => Extended.Contains(c));
                return length <= 160 ? 1 : (length + 152) / 153;
            }
            return text.Length <= 70 ? 1 : (text.Length + 66) / 67;
        }
    }
}
