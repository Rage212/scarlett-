using Scarlett.Services.Sleep;
using System.Collections.Generic;
using Xunit;
using R = Scarlett.Services.Sleep.PanelOffRules;

namespace Scarlett.Tests
{
    public sealed class PanelRouteTests
    {
        private static readonly (int, int)? PanelOnly = (1, 0);

        [Fact]
        public void UsedFromBuiltInOnlyWithJustThePanel() =>
            Assert.Equal(PanelRoute.Use, R.ShouldUse(true, false, R.BuiltInOnly, PanelOnly));

        [Fact]
        public void NotWithoutTheTasks() =>
            Assert.Equal(PanelRoute.NotInstalled, R.ShouldUse(false, false, R.BuiltInOnly, PanelOnly));

        [Fact]
        public void NotWhileAnEarlierSwitchIsUnfinished() =>
            Assert.Equal(PanelRoute.EarlierSwitchNotCleanedUp, R.ShouldUse(true, true, R.BuiltInOnly, PanelOnly));

        [Theory]
        [InlineData(R.Duplicate)]
        [InlineData(R.Extend)]
        [InlineData(R.SecondOnly)]
        public void NotFromAnyOtherLayout(uint layout) =>
            Assert.Equal(PanelRoute.NotBuiltInOnly, R.ShouldUse(true, false, layout, PanelOnly));

        [Fact]
        public void NotWhenTheLayoutCantBeRead() =>
            Assert.Equal(PanelRoute.LayoutUnreadable, R.ShouldUse(true, false, 0, PanelOnly));

        [Fact]
        public void NotWithAMonitorOrDockConnected()
        {
            // "PC screen only" with a TV plugged in still counts: the user's own setup is left alone.
            Assert.Equal(PanelRoute.OtherDisplayConnected, R.ShouldUse(true, false, R.BuiltInOnly, (1, 1)));
            Assert.Equal(PanelRoute.OtherDisplayConnected, R.ShouldUse(true, false, R.BuiltInOnly, (1, 2)));
        }

        [Fact]
        public void NotWithoutABuiltInPanelOrWhenDisplaysCantBeRead()
        {
            Assert.Equal(PanelRoute.NoBuiltInPanel, R.ShouldUse(true, false, R.BuiltInOnly, (0, 1)));
            Assert.Equal(PanelRoute.DisplaysUnreadable, R.ShouldUse(true, false, R.BuiltInOnly, null));
        }
    }

    public sealed class PanelLeaveTests
    {
        [Fact]
        public void WithoutTheMarkerTheLayoutIsNeverTouched()
        {
            // An "external only" layout of the user's own, with a real monitor, is none of Scarlett's business.
            foreach (uint layout in new uint[] { 0, R.BuiltInOnly, R.Duplicate, R.Extend, R.SecondOnly })
                Assert.Equal(PanelLayoutStep.NothingToDo, R.NextLayoutStep(false, layout, 0, false));
        }

        [Fact]
        public void BuiltInOnlyIsAskedForThenVerified()
        {
            Assert.Equal(PanelLayoutStep.ApplyBuiltInOnly, R.NextLayoutStep(true, R.SecondOnly, 0, false));
            Assert.Equal(PanelLayoutStep.ApplyBuiltInOnly, R.NextLayoutStep(true, R.SecondOnly, 1, false));
            Assert.Equal(PanelLayoutStep.Verified, R.NextLayoutStep(true, R.BuiltInOnly, 1, false));
        }

        [Fact]
        public void ExtendIsTheLastResortForThePicture()
        {
            Assert.Equal(PanelLayoutStep.ApplyExtend, R.NextLayoutStep(true, R.SecondOnly, R.BuiltInAttempts, false));
            Assert.Equal(PanelLayoutStep.GiveUp, R.NextLayoutStep(true, R.SecondOnly, R.BuiltInAttempts, true));
            Assert.Equal(PanelLayoutStep.GiveUp, R.NextLayoutStep(true, R.Extend, R.BuiltInAttempts, false));
        }

        [Theory]
        [InlineData(R.SecondOnly)]
        [InlineData(R.Extend)]
        [InlineData(R.Duplicate)]
        [InlineData(0u)]
        public void TheOffTaskNeverRunsUnlessTheLayoutIsBuiltInOnly(uint layout)
        {
            foreach (var state in new[] { VirtualDisplayState.On, VirtualDisplayState.Unknown })
                Assert.Equal(PanelOffStep.KeepMarker, R.NextOffStep(true, layout, state, offTaskRun: false));
        }

        [Fact]
        public void TheOffTaskRunsOnceWithTheLayoutVerified()
        {
            Assert.Equal(PanelOffStep.RunOffTask, R.NextOffStep(true, R.BuiltInOnly, VirtualDisplayState.On, false));
            Assert.Equal(PanelOffStep.RunOffTask, R.NextOffStep(true, R.BuiltInOnly, VirtualDisplayState.Unknown, false));
            Assert.Equal(PanelOffStep.KeepMarker, R.NextOffStep(true, R.BuiltInOnly, VirtualDisplayState.On, true));
        }

        [Fact]
        public void TheMarkerGoesOnlyOnceTheDisplayIsConfirmedOff()
        {
            Assert.Equal(PanelOffStep.RemoveMarker, R.NextOffStep(true, R.BuiltInOnly, VirtualDisplayState.Off, true));
            Assert.Equal(PanelOffStep.RemoveMarker, R.NextOffStep(true, R.BuiltInOnly, VirtualDisplayState.Off, false)); // never came on
            Assert.Equal(PanelOffStep.KeepMarker, R.NextOffStep(true, R.BuiltInOnly, VirtualDisplayState.Unknown, true));
            Assert.Equal(PanelOffStep.NothingToDo, R.NextOffStep(false, R.SecondOnly, VirtualDisplayState.On, false));
        }

        /// <summary>
        /// The whole way out against a made-up Windows, the way PanelOff drives the rules: whatever the layout does, the
        /// Off task is only ever started with the layout at built-in only, and the marker only goes with the display off.
        /// </summary>
        [Theory]
        [InlineData(R.SecondOnly, 0, true)]   // the switch worked; Windows takes the first request
        [InlineData(R.SecondOnly, 1, true)]   // the first request doesn't stick
        [InlineData(R.SecondOnly, 9, true)]   // built-in only never sticks: extend, and the display stays on
        [InlineData(R.BuiltInOnly, 0, true)]  // left before the monitor appeared
        [InlineData(R.BuiltInOnly, 0, false)] // the Off task doesn't take
        public void TheWayOutKeepsItsOrder(uint startLayout, int refusals, bool offWorks)
        {
            uint layout = startLayout;
            var display = VirtualDisplayState.On;
            bool marker = true;
            var log = new List<string>();

            int tries = 0;
            bool extend = false;
            for (bool done = false; !done;)
            {
                switch (R.NextLayoutStep(marker, layout, tries, extend))
                {
                    case PanelLayoutStep.ApplyBuiltInOnly:
                        tries++;
                        if (refusals-- <= 0) layout = R.BuiltInOnly;
                        break;
                    case PanelLayoutStep.ApplyExtend:
                        extend = true;
                        layout = R.Extend;
                        break;
                    default:
                        done = true;
                        break;
                }
            }
            log.Add("picture " + R.LayoutName(layout));

            bool ran = false;
            for (int guard = 0; guard < 10; guard++)
            {
                var step = R.NextOffStep(marker, layout, display, ran);
                if (step == PanelOffStep.RunOffTask)
                {
                    Assert.Equal(R.BuiltInOnly, layout);
                    ran = true;
                    log.Add("off task");
                    if (offWorks) display = VirtualDisplayState.Off;
                    continue;
                }
                if (step == PanelOffStep.RemoveMarker)
                {
                    Assert.Equal(VirtualDisplayState.Off, display);
                    marker = false;
                    log.Add("marker removed");
                }
                break;
            }

            if (layout != R.BuiltInOnly)
            {
                Assert.DoesNotContain("off task", log);
                Assert.True(marker);
                Assert.NotEqual(R.SecondOnly, layout); // the picture is back either way
            }
            else Assert.Equal(offWorks, !marker);
        }
    }
}
