using Scarlett.Services;
using Scarlett.Services.Sleep;
using System;
using Xunit;
using R = Scarlett.Services.FullScreenRules;

namespace Scarlett.Tests
{
    public sealed class FullScreenRulesTests
    {
        private static readonly ScreenBox Panel = new(0, 0, 1920, 1080);
        // What the device showed: maximized with a dialog frame, the client area 2 logical px (3 physical) in on every side.
        private static readonly ScreenBox Framed = new(-3, -3, 1926, 1086);

        [Fact]
        public void FullScreenOnItsDisplayFits() =>
            Assert.Equal(FullScreenVerdict.Fits, R.Check(true, true, false, Panel, Panel, false, true));

        [Fact]
        public void NothingWhenFullScreenIsntWanted() =>
            Assert.Equal(FullScreenVerdict.NotWanted, R.Check(false, false, true, Framed, Panel, false, true));

        [Fact]
        public void OutOfFullScreenIsRepaired() =>
            Assert.Equal(FullScreenVerdict.Repair, R.Check(true, false, true, Framed, Panel, false, true));

        [Fact]
        public void OverlappedAtTheRightSizeStillNeedsRepair() =>
            // Overlapped at exactly the display's bounds is still not the full-screen presenter.
            Assert.Equal(FullScreenVerdict.Repair, R.Check(true, false, true, Panel, Panel, false, true));

        [Fact]
        public void FullScreenAtTheVirtualDisplaysSizeIsRepaired() =>
            Assert.Equal(FullScreenVerdict.Repair, R.Check(true, true, false, new ScreenBox(0, 0, 2560, 1440), Panel, false, true));

        [Fact]
        public void WaitsWhileTheDisplayIsChanging() =>
            Assert.Equal(FullScreenVerdict.WaitForDisplay, R.Check(true, false, true, Framed, Panel, true, true));

        [Fact]
        public void WaitsWhileAGameIsInFront() =>
            Assert.Equal(FullScreenVerdict.WaitForFront, R.Check(true, false, true, Framed, Panel, false, false));

        [Fact]
        public void AFittingWindowNeedsNothingEvenMidChange() =>
            Assert.Equal(FullScreenVerdict.Fits, R.Check(true, true, false, Panel, Panel, true, false));

        [Fact]
        public void AFrameOnAFullScreenWindowIsRepaired() =>
            // AppWindow still says full screen at the display's size, but the window's styles gave it a frame again.
            Assert.Equal(FullScreenVerdict.Repair, R.Check(true, true, true, Panel, Panel, false, true));

        [Fact]
        public void AFrameOnAFullScreenWindowWaitsForAGameInFront() =>
            Assert.Equal(FullScreenVerdict.WaitForFront, R.Check(true, true, true, Panel, Panel, false, false));

        [Fact]
        public void AFrameOnAFullScreenWindowWaitsWhileTheDisplayIsChanging() =>
            Assert.Equal(FullScreenVerdict.WaitForDisplay, R.Check(true, true, true, Panel, Panel, true, true));

        [Fact]
        public void RepairsAreCappedThenComeBackAfterQuiet()
        {
            var budget = new RestartBudget(R.RepairAttempts, R.RepairWindow);
            var start = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < R.RepairAttempts; i++) Assert.True(budget.TryConsume(start.AddSeconds(i)));
            Assert.False(budget.TryConsume(start.AddSeconds(3)));
            Assert.False(budget.TryConsume(start.AddSeconds(8)));
            Assert.True(budget.TryConsume(start.AddSeconds(2) + R.RepairWindow));
        }

        [Fact]
        public void BoxReadsLikeTheLog() =>
            Assert.Equal("1920 × 1080 at 0,0", Panel.ToString());
    }
}
