using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Stick dead zones and vibration strength for the Ally's controller chip: the reports' bytes, the ranges values are
    /// kept in before they reach the chip, which models get them, and when anything is written at all.
    /// </summary>
    public sealed class ControllerFeelTests
    {
        [Fact]
        public void DeadZoneReportIsCommand4WithInnerAndOuterPerStick()
        {
            var report = ControllerFeel.DeadZoneReport(new StickDeadZones { LeftInner = 10, LeftOuter = 90, RightInner = 5, RightOuter = 95 });
            Assert.Equal(ControllerFeel.ReportLength, report.Length);
            Assert.Equal(new byte[] { 0x5A, 0xD1, 0x04, 0x04, 10, 90, 5, 95 }, report[..8]);
            Assert.All(report[8..], b => Assert.Equal(0, b));
        }

        [Fact]
        public void DeadZoneReportForTheChipsOwnBehaviourIsZeroToFull()
        {
            var report = ControllerFeel.DeadZoneReport(new StickDeadZones());
            Assert.Equal(new byte[] { 0x5A, 0xD1, 0x04, 0x04, 0, 100, 0, 100 }, report[..8]);
        }

        [Fact]
        public void VibrationReportIsCommand6WithBothMotorsAtTheStrength()
        {
            var report = ControllerFeel.VibrationReport(60);
            Assert.Equal(ControllerFeel.ReportLength, report.Length);
            Assert.Equal(new byte[] { 0x5A, 0xD1, 0x06, 0x02, 60, 60 }, report[..6]);
            Assert.All(report[6..], b => Assert.Equal(0, b));
        }

        [Fact]
        public void TriggerVibrationReportIsCommand1CLaidOutLikeTheGrips()
        {
            var report = ControllerFeel.TriggerVibrationReport(30);
            Assert.Equal(new byte[] { 0x5A, 0xD1, 0x1C, 0x02, 30, 30 }, report[..6]);
        }

        [Theory]
        [InlineData(-20, 0)]
        [InlineData(0, 0)]
        [InlineData(55, 55)]
        [InlineData(100, 100)]
        [InlineData(250, 100)]
        public void VibrationNeverLeavesZeroToHundred(int asked, int sent)
        {
            Assert.Equal(sent, ControllerFeel.ClampVibration(asked));
            Assert.Equal((byte)sent, ControllerFeel.VibrationReport(asked)[4]);
            Assert.Equal((byte)sent, ControllerFeel.VibrationReport(asked)[5]);
        }

        [Fact]
        public void AnInnerDeadZoneAboveTheOuterOneCantBeSent()
        {
            // Settings edited by hand, or from a future version with wider ranges.
            var report = ControllerFeel.DeadZoneReport(new StickDeadZones { LeftInner = 90, LeftOuter = 10, RightInner = -5, RightOuter = 300 });
            Assert.Equal(ControllerFeel.InnerMax, report[4]);
            Assert.Equal(ControllerFeel.OuterMin, report[5]);
            Assert.Equal(0, report[6]);
            Assert.Equal(100, report[7]);
            Assert.True(report[4] < report[5]);
        }

        [Fact]
        public void TheRangesDontMeet() => Assert.True(ControllerFeel.InnerMax < ControllerFeel.OuterMin);

        [Theory]
        [InlineData(0, false, -1, 0)]
        [InlineData(0, false, 1, 5)]
        [InlineData(40, false, 1, 40)]
        [InlineData(100, true, 1, 100)]
        [InlineData(100, true, -1, 95)]
        [InlineData(60, true, -1, 60)]
        public void StepsStayInTheirRange(int value, bool outer, int dir, int expected) =>
            Assert.Equal(expected, ControllerFeel.StepDeadZone(value, outer, dir));

        [Theory]
        [InlineData(100, 1, 100)]
        [InlineData(100, -1, 90)]
        [InlineData(0, -1, 0)]
        [InlineData(5, -1, 0)]
        public void VibrationStepsStayInRange(int value, int dir, int expected) =>
            Assert.Equal(expected, ControllerFeel.StepVibration(value, dir));

        [Fact]
        public void FractionsReachBothEnds()
        {
            Assert.Equal(0, ControllerFeel.DeadZoneFraction(0, outer: false));
            Assert.Equal(1, ControllerFeel.DeadZoneFraction(ControllerFeel.InnerMax, outer: false));
            Assert.Equal(0, ControllerFeel.DeadZoneFraction(ControllerFeel.OuterMin, outer: true));
            Assert.Equal(1, ControllerFeel.DeadZoneFraction(100, outer: true));
        }

        [Fact]
        public void WithChangesOneValueAndKeepsTheRest()
        {
            var zones = new StickDeadZones { LeftInner = 10, LeftOuter = 90, RightInner = 5, RightOuter = 95 };
            var changed = zones.With(left: false, outer: true, 80);
            Assert.Equal((10, 90), changed.Of(true));
            Assert.Equal((5, 80), changed.Of(false));
            Assert.Equal((5, 95), zones.Of(false)); // the original is untouched
            Assert.Equal((ControllerFeel.InnerMax, 90), zones.With(left: true, outer: false, 99).Of(true));
        }

        [Fact]
        public void NothingIsWrittenUntilSomethingWasSet()
        {
            Assert.Null(ControllerFeel.DeadZonesFor(null, null, anyGameHasOwn: false));
            Assert.Null(ControllerFeel.VibrationFor(null, null, anyGameHasOwn: false));
        }

        [Fact]
        public void AGameUsesItsOwnElseTheDefault()
        {
            var own = new StickDeadZones { LeftInner = 15 };
            var fallback = new StickDeadZones { LeftInner = 5 };
            Assert.Equal(own, ControllerFeel.DeadZonesFor(own, fallback, anyGameHasOwn: true));
            Assert.Equal(fallback, ControllerFeel.DeadZonesFor(null, fallback, anyGameHasOwn: true));
            Assert.Equal(40, ControllerFeel.VibrationFor(40, 70, anyGameHasOwn: true));
            Assert.Equal(70, ControllerFeel.VibrationFor(null, 70, anyGameHasOwn: true));
        }

        [Fact]
        public void OnceAGameHasItsOwnEveryOtherContextGetsTheChipsOwnBack()
        {
            Assert.Equal(new StickDeadZones(), ControllerFeel.DeadZonesFor(null, null, anyGameHasOwn: true));
            Assert.Equal(ControllerFeel.VibrationDefault, ControllerFeel.VibrationFor(null, null, anyGameHasOwn: true));
        }

        [Fact]
        public void StoredValuesAreClampedOnTheWayOut()
        {
            Assert.Equal(100, ControllerFeel.VibrationFor(180, null, anyGameHasOwn: false));
            Assert.Equal(ControllerFeel.InnerMax, ControllerFeel.DeadZonesFor(new StickDeadZones { RightInner = 70 }, null, false)!.RightInner);
        }

        [Theory]
        [InlineData("RC71L", true)]   // ROG Ally
        [InlineData("RC72L", true)]   // ROG Ally X
        [InlineData("RC73Y", true)]   // ROG Xbox Ally
        [InlineData("RC73X", true)]   // ROG Xbox Ally X
        [InlineData("RC74X", false)]  // ROG Xbox Ally X20: Scarlett doesn't open its controller
        [InlineData("RC75Z", false)]  // an Ally Scarlett doesn't know yet
        [InlineData(null, false)]
        public void OnlyTheAllysWhoseChipScarlettWrites(string? board, bool supported) =>
            Assert.Equal(supported, ControllerFeel.Supports(board));

        [Theory]
        [InlineData("RC73X", true)]
        [InlineData("RC73Y", true)]
        [InlineData("RC72L", false)]
        [InlineData("RC71L", false)]
        public void TriggerMotorsOnlyOnTheXboxAllys(string board, bool expected) =>
            Assert.Equal(expected, ControllerFeel.SetsTriggerMotors(board));

        [Fact]
        public void TheDeadZonesPageListsEachSticksInnerThenOuterLeftFirst()
        {
            Assert.Equal(new[] { (true, false), (true, true), (false, false), (false, true) }, ControllerFeel.DeadZoneOrder);
        }

        [Theory]
        [InlineData(null, true)]   // from the Adjust page: the left stick's inner dead zone
        [InlineData(true, true)]   // from LS's own menu
        [InlineData(false, false)] // from RS's own menu: the right stick's inner dead zone
        public void TheDeadZonesPageOpensOnTheSticksInnerDeadZone(bool? from, bool left)
        {
            var first = ControllerFeel.DeadZoneOrder[ControllerFeel.FirstDeadZone(from)];
            Assert.Equal((left, false), first);
        }

        [Theory]
        [InlineData(0, false, true)]
        [InlineData(5, false, false)]
        [InlineData(60, true, false)]
        [InlineData(100, true, false)]
        public void OnlyAnInnerDeadZoneOfZeroReadsNone(int value, bool outer, bool none) =>
            Assert.Equal(none, ControllerFeel.IsNoDeadZone(value, outer));

        // ── Pulses at the rings on the dead zones page ──────────────────

        /// <summary>A tracker that has opened (and settled) with the stick centred, at time 1000 ms.</summary>
        private static StickRingTracker Settled(int inner = 10, int outer = 90)
        {
            var t = new StickRingTracker();
            Assert.Equal(StickRing.None, t.Update(0, 0, inner, outer, 0));
            Assert.Equal(StickRing.None, t.Update(0, 0, inner, outer, 1000));
            return t;
        }

        [Fact]
        public void PushingOutPulsesAtTheInnerRingThenTheOuterOnceEach()
        {
            var t = Settled();
            var seen = new System.Collections.Generic.List<StickRing>();
            long now = 1000;
            for (double r = 0; r <= 1.0001; r += 0.01) seen.Add(t.Update(r, 0, 10, 90, now += 16));
            for (int i = 0; i < 20; i++) seen.Add(t.Update(1, 0, 10, 90, now += 16)); // held at full tilt
            Assert.Equal(new[] { StickRing.Inner, StickRing.Outer }, seen.FindAll(r => r != StickRing.None));
        }

        [Fact]
        public void RestingOnARingWithJitterDoesntRepeat()
        {
            var t = Settled();
            long now = 1000;
            int inner = 0, outer = 0;
            // On the edge of leaving the dead zone, then on the edge of full tilt: readings wobble a little either side.
            double[] jitter = { 0.03, 0.05, 0.02, 0.045, 0.035, 0.06, 0.025, 0.05 };
            for (int i = 0; i < 200; i++) if (t.Update(jitter[i % jitter.Length], 0, 10, 90, now += 16) == StickRing.Inner) inner++;
            double[] edge = { 0.94, 0.96, 0.93, 0.97, 0.91, 0.955, 0.9, 0.96 };
            for (int i = 0; i < 200; i++) if (t.Update(0, edge[i % edge.Length], 10, 90, now += 16) == StickRing.Outer) outer++;
            Assert.Equal(1, inner);
            Assert.Equal(1, outer);
        }

        [Fact]
        public void ComingBackInAndGoingOutAgainPulsesAgain()
        {
            var t = Settled();
            long now = 1000;
            Assert.Equal(StickRing.Inner, t.Update(0.5, 0, 10, 90, now += 200));
            Assert.Equal(StickRing.Outer, t.Update(1, 0, 10, 90, now += 200));
            // Back from full tilt only part way: the outer ring isn't re-armed by a small wobble...
            Assert.Equal(StickRing.None, t.Update(0.92, 0, 10, 90, now += 200));
            Assert.Equal(StickRing.None, t.Update(1, 0, 10, 90, now += 200));
            // ...but clearly back it is, and coming back in doesn't pulse.
            Assert.Equal(StickRing.None, t.Update(0.6, 0, 10, 90, now += 200));
            Assert.Equal(StickRing.Outer, t.Update(1, 0, 10, 90, now += 200));
            Assert.Equal(StickRing.None, t.Update(0, 0, 10, 90, now += 200));
            Assert.Equal(StickRing.Inner, t.Update(0, -0.3, 10, 90, now += 200));
        }

        [Fact]
        public void AnInnerDeadZoneOfNoneHasNoInnerPulse()
        {
            var t = Settled(inner: 0, outer: 100);
            long now = 1000;
            var seen = new System.Collections.Generic.List<StickRing>();
            for (double r = 0; r <= 1.0001; r += 0.05) seen.Add(t.Update(0, r, 0, 100, now += 16));
            Assert.Equal(new[] { StickRing.Outer }, seen.FindAll(r => r != StickRing.None));
        }

        [Fact]
        public void ADiagonalThatStopsShortOfOneStillReachesFullTilt()
        {
            var t = Settled(inner: 0, outer: 100);
            // 0.97 out along the diagonal, as a stick with no outer dead zone may read there.
            double d = 0.97 / System.Math.Sqrt(2);
            Assert.Equal(StickRing.Outer, t.Update(d, d, 0, 100, 1200));
        }

        [Fact]
        public void AQuickFlickFromTheCentreToFullTiltPulsesOnceAtTheOuterRing()
        {
            var t = Settled();
            Assert.Equal(StickRing.Outer, t.Update(1, 0, 10, 90, 1200));
            Assert.Equal(StickRing.None, t.Update(1, 0, 10, 90, 1216));
        }

        [Fact]
        public void ChangingADeadZoneUnderARestingStickDoesntPulse()
        {
            var t = Settled(inner: 15);
            long now = 1000;
            // Resting just past the inner dead zone's edge, already out (pulsed once).
            Assert.Equal(StickRing.Inner, t.Update(0.2, 0, 15, 90, now += 16));
            // The inner dead zone is raised past the stick: its reading drops to 0 once the chip has the new value...
            Assert.Equal(StickRing.None, t.Update(0.2, 0, 20, 90, now += 16));
            Assert.Equal(StickRing.None, t.Update(0, 0, 20, 90, now += 30));
            // ...and lowered again: the reading comes back without the stick moving. Neither is a crossing.
            Assert.Equal(StickRing.None, t.Update(0, 0, 15, 90, now += 200));
            Assert.Equal(StickRing.None, t.Update(0.2, 0, 15, 90, now += 30));
            for (int i = 0; i < 40; i++) Assert.Equal(StickRing.None, t.Update(0.2, 0, 15, 90, now += 16));
            // An outer dead zone lowered under a stick held near the edge brings it to full tilt: quietly too.
            Assert.Equal(StickRing.None, t.Update(0.85, 0, 15, 90, now += 16));
            Assert.Equal(StickRing.None, t.Update(0.85, 0, 15, 85, now += 16));
            Assert.Equal(StickRing.None, t.Update(1, 0, 15, 85, now += 30));
            for (int i = 0; i < 40; i++) Assert.Equal(StickRing.None, t.Update(1, 0, 15, 85, now += 16));
            // Once settled, a real crossing pulses as before.
            Assert.Equal(StickRing.None, t.Update(0, 0, 15, 85, now += 16));
            Assert.Equal(StickRing.Inner, t.Update(0.3, 0, 15, 85, now += 16));
        }

        [Fact]
        public void TheStickIsFollowedQuietlyWhenThePageOpensOrComesBack()
        {
            var t = new StickRingTracker();
            // Opened with the stick held at full tilt: no pulse, and none while it stays there.
            Assert.Equal(StickRing.None, t.Update(1, 0, 10, 90, 0));
            Assert.Equal(StickRing.None, t.Update(1, 0, 10, 90, 1000));
            t.Reset();
            Assert.Equal(StickRing.None, t.Update(0, 0.5, 10, 90, 5000));
            Assert.Equal(StickRing.None, t.Update(0, 0.5, 10, 90, 6000));
        }
    }
}
