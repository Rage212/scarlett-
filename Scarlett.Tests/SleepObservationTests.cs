using System;
using Scarlett.Models;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class SleepObservationTests
    {
        [Theory]
        [InlineData(true, 90, 87, 30, 6d)]
        [InlineData(false, 90, 87, 30, null)]
        [InlineData(true, 90, 87, 10, null)]
        [InlineData(true, 90, 92, 30, null)]
        [InlineData(true, null, 86, 30, null)]
        [InlineData(true, 90, 90, 30, 0d)]
        public void EstimatesDrainOnlyWithComparableBatterySamples(bool discharged, int? before, int? after,
            int minutes, double? pointsPerHour)
        {
            var start = DateTimeOffset.UnixEpoch;
            var item = new SleepObservation(start, start.AddMinutes(minutes), before, after, discharged, false);

            Assert.Equal(pointsPerHour, item.BatteryDrainPerHour);
        }

        [Fact]
        public void AClockAdjustmentDoesNotProduceNegativeDuration()
        {
            var start = DateTimeOffset.UnixEpoch;
            var item = new SleepObservation(start, start.AddMinutes(-1), 80, 79, true, true);

            Assert.Equal(TimeSpan.Zero, item.Duration);
            Assert.Null(item.BatteryDrainPerHour);
        }
    }
}
