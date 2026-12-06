using System.Text.Json;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests;

public sealed class OverlayPluginTests
{
    [Theory]
    [InlineData("battery.read", 1, "battery-glance", true)]
    [InlineData("lossless-scaling.open", 1, "lossless-scaling", true)]
    [InlineData("none", 1, "info", true)]
    [InlineData("process.run", 1, "battery-glance", false)]
    [InlineData("battery.read", 2, "battery-glance", false)]
    [InlineData("battery.read", 1, "../battery", false)]
    public void CatalogueAllowsOnlyCompatibleDeclarativeCards(string permission, int api, string id, bool valid)
    {
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(
            new { api, id, version = "1.0.0", name = "Battery", description = "Battery status", permission }));
        Assert.Equal(valid, OverlayPlugin.Parse(json.RootElement) != null);
    }
}
