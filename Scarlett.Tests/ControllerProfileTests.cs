using Scarlett.Models;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ControllerProfileTests
    {
        [Fact]
        public void VersionOneProfileRoundTripsControllerAndKeyboardMappings()
        {
            var profile = new ControllerProfile(1, new() { [GamepadInputId.BackLeft] = 65 },
                new() { [GamepadInputId.BackRight] = GamepadInputId.Nothing }, 20, 90);

            var imported = Assert.IsType<ControllerProfile>(ControllerProfile.Parse(profile.Export()));

            Assert.Equal(65, imported.Keyboard[GamepadInputId.BackLeft]);
            Assert.Equal(GamepadInputId.Nothing, imported.Controller[GamepadInputId.BackRight]);
            Assert.Equal(20, imported.LeftTrigger);
            Assert.Equal(90, imported.RightTrigger);
        }

        [Theory]
        [InlineData("""{"version":2,"keyboard":{},"controller":{}}""")]
        [InlineData("""{"version":1,"keyboard":{"Nothing":65},"controller":{}}""")]
        [InlineData("""{"version":1,"keyboard":{"A":255},"controller":{}}""")]
        [InlineData("""{"version":1,"keyboard":{},"controller":{"A":"Reserved"}}""")]
        [InlineData("""{"version":1,"keyboard":{},"controller":{},"leftTrigger":10}""")]
        [InlineData("""{"version":1,"keyboard":{},"controller":{},"leftTrigger":101,"rightTrigger":100}""")]
        public void RejectsIncompatibleAndInvalidMappings(string json) => Assert.Null(ControllerProfile.Parse(json));
    }
}
