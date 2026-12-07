using Scarlett.Services;
using System;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The stick dead zones page holds the sticks off navigation while it takes the controller. A hold that no longer
    /// applies, or is let go (even twice), must leave the sticks navigating again.
    /// </summary>
    public sealed class StickNavigationTests
    {
        [Fact]
        public void SticksNavigateWhenNothingHoldsThem() => Assert.True(StickNavigation.Active);

        [Fact]
        public void AHoldThatAppliesStopsThemUntilLetGo()
        {
            var hold = StickNavigation.Suspend(() => true);
            Assert.False(StickNavigation.Active);
            hold.Dispose();
            Assert.True(StickNavigation.Active);
        }

        [Fact]
        public void AHoldOnlyCountsWhileItsPageIsOnTop()
        {
            bool onTop = true;
            using var hold = StickNavigation.Suspend(() => onTop);
            Assert.False(StickNavigation.Active);
            onTop = false; // another page or window over it, or the page gone without letting go
            Assert.True(StickNavigation.Active);
            onTop = true;
            Assert.False(StickNavigation.Active);
        }

        [Fact]
        public void LettingGoTwiceIsHarmlessAndLeavesOtherHolds()
        {
            var first = StickNavigation.Suspend(() => true);
            var second = StickNavigation.Suspend(() => true);
            first.Dispose();
            first.Dispose();
            Assert.False(StickNavigation.Active);
            second.Dispose();
            Assert.True(StickNavigation.Active);
        }

        [Fact]
        public void AHoldThatFailsToAnswerLeavesTheSticksWorking()
        {
            using var hold = StickNavigation.Suspend(() => throw new InvalidOperationException());
            Assert.True(StickNavigation.Active);
        }
    }
}
