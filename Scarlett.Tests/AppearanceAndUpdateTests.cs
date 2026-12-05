using System;
using System.Text.Json;
using System.Linq;
using System.Xml.Linq;
using Scarlett.Models;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests;

public sealed class AppearanceAndUpdateTests
{
    [Fact]
    public void DefaultThemeBrushesExistInApplicationXamlBeforeStartup()
    {
        using var xaml = typeof(AppearanceAndUpdateTests).Assembly.GetManifestResourceStream("Scarlett.App.xaml");
        Assert.NotNull(xaml);
        var document = XDocument.Load(xaml!);
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var resources = document.Descendants(presentation + "SolidColorBrush")
            .Where(brush => ((string?)brush.Attribute(x + "Key"))?.StartsWith("Appearance", StringComparison.Ordinal) == true)
            .ToDictionary(brush => (string)brush.Attribute(x + "Key")!, brush => (string?)brush.Attribute("Color"));

        Assert.Equal(AppearanceResources.Entries.Length, resources.Count);
        foreach (var (key, _, original) in AppearanceResources.Entries)
            Assert.Equal($"#{original:X8}", resources[key]);
    }

    [Fact]
    public void PresetsMeetContrastAndRoundTrip()
    {
        foreach (var (_, _, palette) in ThemePalette.BuiltIns)
        {
            Assert.True(palette.IsReadable);
            Assert.Equal(palette, ThemePalette.Parse(palette.ToJson()));
            Assert.True(ThemePalette.Contrast(palette.Button, palette.ButtonText) >= 4.5);
        }
    }

    [Fact]
    public void RejectsUnreadableUnknownAndIncompleteThemes()
    {
        var lowContrast = ThemePalette.Original with { Focus = ThemePalette.Original.Card };
        Assert.Null(ThemePalette.Parse(lowContrast.ToJson()));
        Assert.Null(ThemePalette.Parse(ThemePalette.Original.ToJson().Replace("#111412", "#FF111412")));
        Assert.Null(ThemePalette.Parse(ThemePalette.Original.ToJson().Replace("\"version\": 1", "\"version\": 2")));
        Assert.Null(ThemePalette.Parse("""{"version":1,"colors":{"background":"#000000"}}"""));
    }

    [Fact]
    public void StableAndExperimentalSelectVerifiedForkAssets()
    {
        using var releases = JsonDocument.Parse(ReleaseFeed());
        var stable = ForkRelease.Select(releases.RootElement, new Version(0, 1, 0), "x64", experimental: false, repair: false);
        var experimental = ForkRelease.Select(releases.RootElement, new Version(0, 1, 0), "x64", experimental: true, repair: false);
        Assert.Equal(new Version(0, 2, 0), stable?.Version);
        Assert.Equal(new Version(0, 3, 0), experimental?.Version);
        Assert.Equal("https://github.com/Rage212/scarlett-/releases/download/v0.3.0-experimental/ScarlettForkSetup-0.3.0-x64.exe", experimental?.InstallerUrl.AbsoluteUri);
        Assert.Equal("Wake fixes", experimental?.Notes);
        Assert.Equal(32, experimental?.Sha256.Length);
    }

    [Fact]
    public void RejectsDowngradesAndWrongArchitectureAndRepairsOnlyCurrentVersion()
    {
        using var releases = JsonDocument.Parse(ReleaseFeed());
        Assert.Null(ForkRelease.Select(releases.RootElement, new Version(0, 4, 0), "x64", true, false));
        Assert.Null(ForkRelease.Select(releases.RootElement, new Version(0, 1, 0), "arm64", true, false));
        Assert.Null(ForkRelease.Select(releases.RootElement, new Version(0, 1, 0), "x64", true, true));
        Assert.Equal(new Version(0, 2, 0), ForkRelease.Select(releases.RootElement, new Version(0, 2, 0), "x64", true, true)?.Version);
    }

    private static string ReleaseFeed() => JsonSerializer.Serialize(new[]
    {
        Release("0.2.0", false, "ScarlettForkSetup-0.2.0-x64.exe"),
        Release("0.3.0", true, "ScarlettForkSetup-0.3.0-x64.exe"),
        Release("0.4.0", true, "ScarlettSetup-0.4.0-x64.exe"),
        Release("0.5.0", false, "ScarlettForkSetup-0.5.0-x64.exe", validDigest: false),
    });

    private static object Release(string version, bool preview, string asset, bool validDigest = true) =>
        new { tag_name = "v" + version + (preview ? "-experimental" : ""), prerelease = preview,
            draft = false, body = "Wake fixes",
            assets = new[] { new { name = asset, state = "uploaded", size = 1024,
                digest = validDigest ? "sha256:" + new string('a', 64) : "" } } };
}
