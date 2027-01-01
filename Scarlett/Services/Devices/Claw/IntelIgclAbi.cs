using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Scarlett.Services.Devices
{
    // Independently declared x64 subset of Intel Graphics Control Library 1.1.
    // https://github.com/intel/drivers.gpu.control-library/blob/master/include/igcl_api.h
    // No Intel DLL is redistributed. Native calls use the installed driver's System32 library.
    internal static class IntelIgclAbi
    {
        internal const uint EnumType = 4, Scope = 15, LowLatency = 16, FrameGeneration = 17;
        internal static readonly string[] FrameGenerationLabels = { "Application default", "2×", "3×", "4×" };
        internal static readonly string[] LowLatencyLabels = { "Off", "On", "On + boost" };
        internal static string[] Labels(uint feature) => feature == FrameGeneration ? FrameGenerationLabels :
            feature == LowLatency ? LowLatencyLabels : Array.Empty<string>();

        internal static bool ValidExecutable(string? name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 127 || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || name.Length <= 4 || name.Trim() != name) return false;
            // Driver parameter is a signed byte count; avoid ANSI conversion ambiguities and paths.
            foreach (char c in name)
                if (c < 32 || c > 126 || "\\/:*?\"<>|".IndexOf(c) >= 0) return false;
            return true;
        }
        internal static bool Supports(ulong mask, uint choice) => choice < 64 && (mask & (1UL << (int)choice)) != 0;
        internal static string Label(uint feature, uint value) =>
            value < (uint)Labels(feature).Length ? Labels(feature)[(int)value] : "Unknown driver value";

        [StructLayout(LayoutKind.Explicit, Size = 36)]
        internal struct Init
        {
            [FieldOffset(0)] public uint Size;
            [FieldOffset(4)] public byte Version;
            [FieldOffset(8)] public uint AppVersion;
            [FieldOffset(12)] public uint Flags;
            [FieldOffset(16)] public uint SupportedVersion;
        }
        [StructLayout(LayoutKind.Explicit, Size = 320)]
        internal struct Adapter
        {
            [FieldOffset(0)] public uint Size;
            [FieldOffset(4)] public byte Version;
            [FieldOffset(8)] public IntPtr DeviceId;
            [FieldOffset(16)] public uint DeviceIdSize;
            [FieldOffset(20)] public uint DeviceType;
            [FieldOffset(64)] public uint Vendor;
            [FieldOffset(188)] public uint Flags;
        }
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        internal struct Caps
        {
            [FieldOffset(0)] public uint Size;
            [FieldOffset(4)] public byte Version;
            [FieldOffset(8)] public uint Count;
            [FieldOffset(16)] public IntPtr Details;
        }
        [StructLayout(LayoutKind.Explicit, Size = 72)]
        internal struct Detail
        {
            [FieldOffset(0)] public uint Feature;
            [FieldOffset(4)] public uint ValueType;
            [FieldOffset(8)] public ulong SupportedTypes;
            [FieldOffset(16)] public uint DefaultType;
            [FieldOffset(48)] public byte PerApp;
            [FieldOffset(64)] public ushort MiscSupport;
        }
        [StructLayout(LayoutKind.Explicit, Size = 56)]
        internal struct GetSet
        {
            [FieldOffset(0)] public uint Size;
            [FieldOffset(4)] public byte Version;
            [FieldOffset(8)] public uint Feature;
            [FieldOffset(16)] public IntPtr AppName;
            [FieldOffset(24)] public sbyte AppLength;
            [FieldOffset(25)] public byte Set;
            [FieldOffset(28)] public uint ValueType;
            [FieldOffset(32)] public uint EnumValue;
        }
    }
}
