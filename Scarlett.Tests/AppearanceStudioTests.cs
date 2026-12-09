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
}
