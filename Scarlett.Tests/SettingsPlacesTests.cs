using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Where the onboarding hints send people in Settings, which can depend on the Settings layout.</summary>
    public sealed class SettingsPlacesTests
    {
        [Theory]
        [InlineData("hub", true)]
        [InlineData("rail", false)]
        [InlineData(null, false)]
        [InlineData("", false)]
        [InlineData("tiles", false)]
        public void OnlyTheSavedTileLayoutIsTheHub(string? layout, bool hub) => Assert.Equal(hub, SettingsPlaces.IsHub(layout));

        [Fact]
        public void ALayoutChoiceIsSavedAsTheValueItIsReadBackAs()
        {
            Assert.Equal("hub", SettingsPlaces.Layout(hub: true));
            Assert.Equal("rail", SettingsPlaces.Layout(hub: false));
            Assert.True(SettingsPlaces.IsHub(SettingsPlaces.Layout(hub: true)));
            Assert.False(SettingsPlaces.IsHub(SettingsPlaces.Layout(hub: false)));
        }

        [Theory]
        [InlineData("hub", "Sleep")]
        [InlineData("rail", "QuickResume")]
        [InlineData(null, "QuickResume")]
        [InlineData("something newer", "QuickResume")]
        public void SleepIsATileInTheHubAndPartOfQuickResumeInTheSidebar(string? layout, string key) =>
            Assert.Equal(key, SettingsPlaces.SleepCategoryKey(layout));

        [Fact]
        public void PlacesAreJoinedWithArrows()
        {
            Assert.Equal("Settings → Quick Resume", SettingsPlaces.Path("Settings", "Quick Resume"));
            Assert.Equal("设置 → 睡眠", SettingsPlaces.Path("设置", "睡眠"));
            Assert.Equal("Settings", SettingsPlaces.Path("Settings"));
        }
    }
}
