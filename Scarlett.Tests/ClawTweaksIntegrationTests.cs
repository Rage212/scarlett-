using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ClawTweaksIntegrationTests
    {
        [Fact]
        public void ClawTweaksIsExclusiveAndTakesPrecedenceOverOem()
        {
            var msi = new ControlAppState(ControlSoftware.MsiCenterM, "MSI Center M", true, true, true, Maker: true);
            var ctw = new ControlAppState(ControlSoftware.ClawTweaks, "Claw Tweaks", true, true, false);
            var apps = new[] { msi, ctw };
            Assert.Equal(ctw, ControlSoftware.Owner(apps, msi.Id));
            Assert.False(ControlSoftware.CanKeep(ctw));
            Assert.Equal<ControlAppState?>(ctw, ControlSoftware.Blocking(apps, null, new[] { ctw.Id }));
            Assert.Contains("XboxGamingBarHelper", ClawExScript.Text);
        }
    }
}
