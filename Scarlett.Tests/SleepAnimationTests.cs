using Scarlett.Services.Sleep;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class SleepAnimationTests
    {
        [Fact]
        public void LightsOutIsTheDefault()
        {
            Assert.Equal(SleepAnimation.LightsOut, SleepAnimations.Default);
            Assert.Equal("lights-out", SleepAnimations.Default.Id());
            Assert.Equal(SleepAnimations.Default, SleepAnimations.All[0]);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("zzz")]
        [InlineData("no such animation")]
        public void MissingOrUnknownNamesGiveTheDefault(string? id) =>
            Assert.Equal(SleepAnimations.Default, SleepAnimations.FromId(id));

        [Theory]
        [InlineData("lights-out", SleepAnimation.LightsOut)]
        [InlineData("breathe", SleepAnimation.Breathe)]
        [InlineData("sundown", SleepAnimation.Sundown)]
        [InlineData("button", SleepAnimation.Button)]
        [InlineData("moon", SleepAnimation.Moon)]
        [InlineData("MOON", SleepAnimation.Moon)]
        public void SavedNamesAreRead(string id, object animation) =>
            Assert.Equal((SleepAnimation)animation, SleepAnimations.FromId(id));

        [Fact]
        public void EveryAnimationIsOfferedOnceAndKeepsItsName()
        {
            Assert.Equal(System.Enum.GetValues<SleepAnimation>().OrderBy(a => a), SleepAnimations.All.OrderBy(a => a));
            Assert.Equal(SleepAnimations.All.Count, SleepAnimations.All.Select(a => a.Id()).Distinct().Count());
            Assert.Equal(SleepAnimations.All.Count, SleepAnimations.All.Select(a => a.NameKey()).Distinct().Count());
            foreach (var animation in SleepAnimations.All) Assert.Equal(animation, SleepAnimations.FromId(animation.Id()));
        }

        [Fact]
        public void SteppingGoesThroughAllOfThemAndRound()
        {
            var seen = new System.Collections.Generic.List<SleepAnimation>();
            var at = SleepAnimations.Default;
            for (int i = 0; i < SleepAnimations.All.Count; i++)
            {
                seen.Add(at);
                at = SleepAnimations.Step(at, 1);
            }
            Assert.Equal(SleepAnimations.All, seen);
            Assert.Equal(SleepAnimations.Default, at);

            Assert.Equal(SleepAnimations.All[^1], SleepAnimations.Step(SleepAnimations.All[0], -1));
            Assert.Equal(SleepAnimations.All[0], SleepAnimations.Step(SleepAnimations.All[1], -1));
        }
    }
}
