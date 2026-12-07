using Scarlett.Services.Power;
using System;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// A switch to Scarlett control that didn't finish leaves Armoury Crate off with the setting still saying it is in
    /// control. Scarlett offers to finish it only when the services are exactly as its own handoff leaves them.
    /// </summary>
    public sealed class UnfinishedSwitchTests
    {
        private static OemServiceState Off(string name) => new(name, Installed: true, Disabled: true, Stopped: true);
        private static readonly OemServiceState[] BothOff = { Off("ArmouryCrateSEService"), Off("ArmouryCrateControlInterface") };

        [Fact]
        public void OffWhenEveryServiceIsDisabledAndStopped() => Assert.True(UnfinishedSwitch.OemSwitchedOff(BothOff));

        [Fact]
        public void NotOffWhileAServiceRuns() =>
            Assert.False(UnfinishedSwitch.OemSwitchedOff(new[] { BothOff[0], BothOff[1] with { Stopped = false } }));

        [Fact]
        public void NotOffWhenAServiceIsOnlyStopped() =>
            // Stopped but set to start: it may just not have started yet.
            Assert.False(UnfinishedSwitch.OemSwitchedOff(new[] { BothOff[0] with { Disabled = false }, BothOff[1] }));

        [Fact]
        public void NotOffWhenAServiceIsMissing()
        {
            Assert.False(UnfinishedSwitch.OemSwitchedOff(new[] { BothOff[0], new OemServiceState("ArmouryCrateControlInterface", false, false, false) }));
            Assert.False(UnfinishedSwitch.OemSwitchedOff(Array.Empty<OemServiceState>()));
        }

        [Fact]
        public void NothingInControlOnlyWhenTheSettingStillSaysArmouryCrate()
        {
            Assert.True(UnfinishedSwitch.NothingInControl(scarlettControl: false, oemSwitchedOff: true));
            Assert.False(UnfinishedSwitch.NothingInControl(scarlettControl: true, oemSwitchedOff: true));
            Assert.False(UnfinishedSwitch.NothingInControl(scarlettControl: false, oemSwitchedOff: false));
        }
    }
}
