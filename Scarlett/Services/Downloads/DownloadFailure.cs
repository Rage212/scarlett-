using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Downloads
{
    /// <summary>Why a download failed, for the parts of the UI that say something different per reason.</summary>
    public enum DownloadFailure { Other, DiskSpace }

    /// <summary>An installer's failure with a known reason; its message is the sentence the Downloads panel shows.</summary>
    internal sealed class InstallFailedException : InvalidOperationException
    {
        public DownloadFailure Reason { get; }

        public InstallFailedException(DownloadFailure reason, string message) : base(message) => Reason = reason;
    }

    /// <summary>
    /// Recognising "not enough disk space" across the three stores, and the one sentence shown for it everywhere (the
    /// Downloads panel, the Windows notification). Pure: no WinUI, so it is tested on its own.
    /// </summary>
    internal static class DownloadFailures
    {
        public const string DiskSpaceMessage = "Not enough disk space";

        // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL, STG_E_MEDIUMFULL: what Windows (and the Store install service, which
        // passes Windows' own errors through) reports when a write runs out of room.
        private static readonly int[] DiskFullResults = { unchecked((int)0x80070070), unchecked((int)0x80070027), unchecked((int)0x80030070) };

        /// <summary>True for an HRESULT that means the disk is full.</summary>
        public static bool IsDiskFull(int? hresult) => hresult is int h && DiskFullResults.Contains(h);

        /// <summary>The reason for a failed job: the installer's own, else a disk-full HRESULT anywhere in the chain.</summary>
        public static DownloadFailure Classify(Exception ex)
        {
            for (Exception? e = ex; e != null; e = e.InnerException)
            {
                if (e is InstallFailedException known) return known.Reason;
                if (IsDiskFull(e.HResult)) return DownloadFailure.DiskSpace;
            }
            return DownloadFailure.Other;
        }

        /// <summary>The message a failed job shows: a clean sentence for a full disk, the exception's text otherwise.</summary>
        public static string MessageFor(Exception ex) =>
            Classify(ex) == DownloadFailure.DiskSpace && ex is not InstallFailedException ? DiskSpaceMessage : ex.Message;

        /// <summary>"Not enough disk space: needs about 42 GB, 12.5 GB free", with whichever figures are known.</summary>
        public static string DiskSpace(double? needed, double? free)
        {
            bool hasNeeded = needed > 0, hasFree = free > 0;
            if (hasNeeded && hasFree) return $"{DiskSpaceMessage}: needs about {Size(needed!.Value)}, {Size(free!.Value)} free";
            if (hasNeeded) return $"{DiskSpaceMessage}: needs about {Size(needed!.Value)}";
            if (hasFree) return $"{DiskSpaceMessage}: {Size(free!.Value)} free";
            return DiskSpaceMessage;
        }

        /// <summary>"12.3 GB": binary units, as the rest of the Downloads panel shows them.</summary>
        public static string Size(double bytes)
        {
            string[] u = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            while (bytes >= 1024 && i < u.Length - 1) { bytes /= 1024; i++; }
            return $"{bytes:0.#} {u[i]}";
        }

        // Legendary refuses before downloading: "Not enough available disk space! 1.23 GiB < 45.67 GiB" (free < needed),
        // printed as a failure line and logged; older builds say "[cli] ERROR: Not enough free disk space". Its warning
        // "Potentially not enough available disk space!" (only with --ignore-free-space, which Scarlett never passes)
        // starts with a small n and isn't matched.
        private static readonly Regex LegendaryLine = new(@"Not enough (?:free |available )?disk space", RegexOptions.Compiled);
        private static readonly Regex LegendaryFigures = new(@"(?<free>[\d.]+)\s*(?<fu>[KMGT]i?B)\s*<\s*(?<need>[\d.]+)\s*(?<nu>[KMGT]i?B)", RegexOptions.Compiled);

        /// <summary>The clean message when Legendary's output says the disk is too full, else null.</summary>
        public static string? FromLegendary(params string?[] outputs)
        {
            foreach (var output in outputs)
            {
                if (output == null) continue;
                foreach (var raw in output.Split('\n'))
                {
                    var line = raw.Trim();
                    if (!LegendaryLine.IsMatch(line)) continue;
                    var m = LegendaryFigures.Match(line);
                    if (!m.Success) return DiskSpaceMessage;
                    return DiskSpace(Bytes(m.Groups["need"].Value, m.Groups["nu"].Value), Bytes(m.Groups["free"].Value, m.Groups["fu"].Value));
                }
            }
            return null;
        }

        private static double? Bytes(string value, string unit)
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return null;
            return unit.ToUpperInvariant()[0] switch
            {
                'K' => v * 1024,
                'M' => v * 1024 * 1024,
                'G' => v * 1024 * 1024 * 1024,
                'T' => v * 1024 * 1024 * 1024 * 1024,
                _ => v,
            };
        }
    }
}
