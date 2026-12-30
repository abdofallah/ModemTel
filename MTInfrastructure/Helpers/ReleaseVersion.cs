namespace MTInfrastructure.Helpers
{
    public static class ReleaseVersion
    {
        public static bool IsNewer(string? candidate, string? current)
        {
            if (!TryParse(candidate, out var candidateVersion, out var candidateIsPreRelease)) return false;
            if (!TryParse(current, out var currentVersion, out var currentIsPreRelease)) return false;

            int comparison = candidateVersion.CompareTo(currentVersion);
            if (comparison != 0) return comparison > 0;

            return currentIsPreRelease && !candidateIsPreRelease;
        }

        private static bool TryParse(string? value, out Version version, out bool isPreRelease)
        {
            version = new Version(0, 0, 0);
            isPreRelease = false;
            if (string.IsNullOrWhiteSpace(value)) return false;

            string text = value.Trim().TrimStart('v', 'V').Split('+')[0];
            int dash = text.IndexOf('-');
            if (dash >= 0)
            {
                isPreRelease = true;
                text = text.Substring(0, dash);
            }

            var parts = text.Split('.');
            if (parts.Length > 3) return false;

            var numbers = new int[3];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], out numbers[i]) || numbers[i] < 0) return false;
            }

            version = new Version(numbers[0], numbers[1], numbers[2]);
            return true;
        }
    }
}
