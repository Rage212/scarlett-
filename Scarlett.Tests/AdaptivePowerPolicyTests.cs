using Scarlett.Services.Power;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class AdaptivePowerPolicyTests
    {
        [Fact]
        public void SlowFramesRequireConsecutiveSamplesBeforeIncreasingPower()
        {
            var policy = new AdaptivePowerPolicy();
            Assert.Equal(15, policy.Evaluate(15, 10, 20, 60, 21, 23, 65));
            Assert.Equal(16, policy.Evaluate(15, 10, 20, 60, 21, 23, 65));
        }

        [Fact]
        public void SlowTailPreventsPowerReductionEvenWhenMeanIsFast()
        {
            var policy = new AdaptivePowerPolicy();
            for (int i = 0; i < 4; i++)
                Assert.Equal(15, policy.Evaluate(15, 10, 20, 60, 15, 24, 65));
        }

        [Fact]
        public void ThermalProtectionReducesPowerWithoutCrossingTheMinimum()
        {
            var policy = new AdaptivePowerPolicy();
            Assert.Equal(13, policy.Evaluate(15, 10, 20, 60, 21, 23, 87));
            Assert.Equal(10, policy.Evaluate(11, 10, 20, 60, 21, 23, 87));
        }

        [Fact]
        public void StableHeadroomLowersPowerAndResetClearsPriorSamples()
        {
            var policy = new AdaptivePowerPolicy();
            Assert.Equal(15, policy.Evaluate(15, 10, 20, 60, 16, 16, 65));
            Assert.Equal(15, policy.Evaluate(15, 10, 20, 60, 16, 16, 65));
            policy.Reset();
            Assert.Equal(15, policy.Evaluate(15, 10, 20, 60, 16, 16, 65));
            Assert.Equal(15, policy.Evaluate(15, 10, 20, 60, 16, 16, 65));
            Assert.Equal(14, policy.Evaluate(15, 10, 20, 60, 16, 16, 65));
        }
    }
}
