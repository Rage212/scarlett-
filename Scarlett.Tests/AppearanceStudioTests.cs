using Scarlett.Theming;
using Xunit;

namespace Scarlett.Tests;

public sealed class AppearanceStudioTests
{
    [Fact]
    public void BuiltInProfilesValidateAndRoundTrip()
    {
        foreach (var preset in StudioProfile.Presets)
        {
            Assert.True(preset.IsValid(), preset.Name);
            Assert.Equal(preset, StudioJson.Import(StudioJson.Export(preset)));
        }
    }

    [Fact]
    public void WeakContrastAndInvalidRgbAreRejected()
    {
        var preset = StudioProfile.Presets[1];
        Assert.False((preset with { Accent = preset.Surface }).IsValid());
        Assert.False((preset with { Focus = 0x1000000 }).IsValid());
        Assert.False((preset with { Background = 0xFFFFFF }).IsValid());
        Assert.False((preset with { LibraryColumns = 2 }).IsValid());
        Assert.False((preset with { MotionPercent = 500 }).IsValid());
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"version":2,"profile":{"name":"Future"}}""")]
    [InlineData("""{"version":1,"profile":{"name":"Foreign","asset":"file.exe"}}""")]
    public void InvalidImportsAreRejected(string json) => Assert.Null(StudioJson.Import(json));

    [Fact]
    public void SavedProfilesUseUniqueNamesAndBoundedSize()
    {
        var profile = StudioProfile.Presets[1];
        Assert.Null(StudioJson.ReadDocument(StudioJson.Write(new(1, profile, [profile, profile with { Name = "aurora" }]))));
        Assert.Null(StudioJson.Import(new string(' ', StudioProfile.FileLimit + 1)));
        Assert.Equal(profile, StudioJson.ReadDocument(StudioJson.Write(new(1, profile, [profile])))?.Active);
    }
    [Fact]
    public void ThemeBundleRoundTripsOnlyItsReferencedAsset()
    {
        byte[] wallpaper = [1, 2, 3, 4];
        var profile = StudioProfile.Signature with { Wallpaper = StudioBundle.AssetId(wallpaper), WallpaperScope = "both",
            HomeTiles = "wide", ResumePlacement = "dock", RecentCount = 12, RingWidth = 4, RingRadius = 12, HudPosition = "bottom-right", HudOpacity = 90, SoundVolume = 50 };
        var bundle = StudioBundle.Read(StudioBundle.Write(profile, wallpaper));
        Assert.Equal(profile, bundle?.Profile);
        Assert.Equal(wallpaper, bundle?.Wallpaper);
        Assert.Null(StudioJson.Import(StudioJson.Export(profile)));
        Assert.Null(StudioBundle.Read(wallpaper));
        Assert.Throws<System.IO.InvalidDataException>(() => StudioBundle.Write(profile, [0, 0, 0, 0]));
    }

    [Fact]
    public void BundleRejectsUnexpectedArchivePaths()
    {
        using var stream = new System.IO.MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            archive.CreateEntry("appearance.json");
            archive.CreateEntry("../wallpaper.image");
        }
        Assert.Null(StudioBundle.Read(stream.ToArray()));
    }
}
