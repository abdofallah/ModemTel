using System.Text.RegularExpressions;

namespace MTInfrastructure.Helpers.PlatformInterop.Linux.Alsa
{
    public static class AlsaUtils
    {
        // Regex to find PCI address and USB port path in a sysfs path
        // Handles variations like 1-3, 1-3.1, etc.
        private static readonly Regex SysfsPathRegex = new Regex(
            @"/(?<pciaddr>\d{4}:\d{2}:\d{2}\.\d{1})/usb\d+/(?<portpath>[\d\.-]+)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Converts a USB device sysfs path to the format often used in ALSA longnames.
        /// e.g., /sys/devices/pci0000:00/0000:00:14.0/usb1/1-3 -> usb-0000:00:14.0-3
        /// </summary>
        /// <param name="sysfsPath">The sysfs path from udev.</param>
        /// <returns>The ALSA USB ID string, or null if conversion fails.</returns>
        public static string? ConvertSysfsPathToAlsaUsbId(string sysfsPath)
        {
            if (string.IsNullOrEmpty(sysfsPath)) return null;

            Match match = SysfsPathRegex.Match(sysfsPath);
            if (match.Success)
            {
                string pciAddr = match.Groups["pciaddr"].Value;
                string portPath = match.Groups["portpath"].Value;
                // Extract the part *after* the first hyphen (if any)
                // Handles "1-3" -> "3", "1-3.2" -> "3.2", "1-10" -> "10"
                int hyphenIndex = portPath.IndexOf('-');
                string portSuffix = (hyphenIndex >= 0 && hyphenIndex < portPath.Length - 1)
                                    ? portPath.Substring(hyphenIndex + 1)
                                    : portPath; // Use full path if no hyphen or hyphen is last char

                return $"usb-{pciAddr}-{portSuffix}";
            }
            Console.WriteLine($"Warning: Could not parse sysfs path for ALSA conversion: {sysfsPath}");
            return null;
        }
    }
}
