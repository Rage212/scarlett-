using System.Globalization;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// Legendary's status block, printed about once a second while it installs (on stderr, behind "[DLManager] INFO:"):
    /// <code>
    ///  - Downloaded: 812.40 MiB, Written: 1650.12 MiB
    ///  + Download	- 10.52 MiB/s (raw) / 24.80 MiB/s (decompressed)
    ///  + Disk	- 24.10 MiB/s (write) / 0.00 MiB/s (read)
    /// </code>
    /// "Downloaded" is compressed network bytes, "Written" what reached the disk after decompression, both counted since
    /// this legendary run started. Read apart, they show whether the download or the decompression is the slow side.
    /// </summary>
    internal static class LegendaryStatus
    {
        private static readonly Regex Totals = new(@"Downloaded:\s*([\d.]+)\s*(\w+),\s*Written:\s*([\d.]+)\s*(\w+)", RegexOptions.Compiled);
        private static readonly Regex Network = new(@"\+ Download\s*-\s*([\d.]+)\s*(\w+)/s\s*\(raw\)\s*/\s*([\d.]+)\s*(\w+)/s\s*\(decompressed\)", RegexOptions.Compiled);
        private static readonly Regex Disk = new(@"\+ Disk\s*-\s*([\d.]+)\s*(\w+)/s\s*\(write\)", RegexOptions.Compiled);

        /// <summary>" - Downloaded: …, Written: …" → both totals in bytes.</summary>
        public static bool TryTotals(string line, out long downloaded, out long written)
        {
            downloaded = written = 0;
            var m = Totals.Match(line);
            if (!m.Success) return false;
            downloaded = (long)ToBytes(m.Groups[1].Value, m.Groups[2].Value);
            written = (long)ToBytes(m.Groups[3].Value, m.Groups[4].Value);
            return true;
        }

        /// <summary>" + Download - … (raw) / … (decompressed)" → both speeds in bytes/s.</summary>
        public static bool TryNetwork(string line, out double raw, out double decompressed)
        {
            raw = decompressed = 0;
            var m = Network.Match(line);
            if (!m.Success) return false;
            raw = ToBytes(m.Groups[1].Value, m.Groups[2].Value);
            decompressed = ToBytes(m.Groups[3].Value, m.Groups[4].Value);
            return true;
        }

        /// <summary>" + Disk - … (write) / … (read)" → the write speed in bytes/s.</summary>
        public static bool TryDiskWrite(string line, out double write)
        {
            write = 0;
            var m = Disk.Match(line);
            if (!m.Success) return false;
            write = ToBytes(m.Groups[1].Value, m.Groups[2].Value);
            return true;
        }

        public static double ToBytes(string value, string unit)
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return 0;
            return unit.ToUpperInvariant() switch
            {
                "KIB" or "KB" => v * 1024,
                "MIB" or "MB" => v * 1024 * 1024,
                "GIB" or "GB" => v * 1024 * 1024 * 1024,
                _ => v,
            };
        }
    }
}
