using System;

namespace Scarlett.Services.Devices
{
    // Official upstream release asset; separately installed, never bundled or silently updated.
    internal static class ClawTweaksRelease
    {
        internal const string FileName = "ClawTweaks_1.0.9.6_Setup.exe";
        internal const long Length = 59546125;
        internal const string Url = "https://github.com/enterTheVoidCode/ClawTweaks/releases/download/1.0.9/" + FileName;
        internal const string Sha256 = "777d1b05f238a719b419d7117858b5f2df6dc2e42d7cf79594be2b403464ce13";
        internal static bool Matches(string? digest, long length) =>
            length == Length && string.Equals(digest, Sha256, StringComparison.OrdinalIgnoreCase);
    }
}
