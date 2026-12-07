using System;
using System.Collections.Generic;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// Reading the power button out of a raw HID report. On the Ally the button is the ACPI "Portable Device Control"
    /// collection (usage page 0x01, usage 0x0D) with one button, System Power Down (0x01/0x81), in report 1:
    /// <c>01 01</c> pressed, <c>01 00</c> released.
    /// </summary>
    internal static class PowerButtonReport
    {
        public const ushort UsagePage = 0x01, CollectionUsage = 0x0D, PowerDownUsage = 0x81;

        public const uint HidpSuccess = 0x00110000, HidpUsageNotFound = 0xC0110004, HidpIncompatibleReportId = 0xC0110010;

        /// <summary>
        /// Pressed or released, from what HidP_GetUsages said about the report, or null when this report says nothing
        /// about the power button. Only when HidP couldn't read the report at all is the Ally's layout assumed.
        /// </summary>
        public static bool? Decide(uint? hidStatus, IReadOnlyCollection<ushort> usages, ReadOnlySpan<byte> report) => hidStatus switch
        {
            HidpSuccess => Contains(usages, PowerDownUsage),
            HidpUsageNotFound or HidpIncompatibleReportId => null,
            _ => FromBytes(report),
        };

        /// <summary>The Ally's layout: a 2-byte report with id 1, the button in bit 0 of the second byte.</summary>
        public static bool? FromBytes(ReadOnlySpan<byte> report) =>
            report.Length == 2 && report[0] == 1 ? (report[1] & 1) != 0 : null;

        private static bool Contains(IReadOnlyCollection<ushort> usages, ushort usage)
        {
            foreach (var u in usages) if (u == usage) return true;
            return false;
        }
    }

    /// <summary>Turns pressed/released reports into one press: down, then up with how long it was held.</summary>
    internal sealed class PowerButtonTracker
    {
        public enum Edge { None, Down, Up, LongHold }

        private bool _down;
        private long _downAt;

        public bool IsDown => _down;

        public (Edge Edge, long HoldMs) Update(bool pressed, long nowMs)
        {
            if (pressed)
            {
                if (_down) return (Edge.None, 0); // repeated report while held
                _down = true;
                _downAt = nowMs;
                return (Edge.Down, 0);
            }
            // A release without a press: the press that woke the device isn't delivered, its release can be.
            if (!_down) return (Edge.None, 0);
            _down = false;
            long held = Math.Max(0, nowMs - _downAt);
            return (held > PowerButtonProtocol.LongHoldMs ? Edge.LongHold : Edge.Up, held);
        }
    }
}
