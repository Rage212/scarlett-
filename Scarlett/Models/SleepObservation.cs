using System;

namespace Scarlett.Models
{
    internal sealed record SleepObservation(DateTimeOffset DisplayOff, DateTimeOffset DisplayOn, int? BatteryBefore,
        int? BatteryAfter, bool Discharged, bool SuspendBroadcast, bool? GameRestored = null,
        long? WakeToGameMs = null, long? ControllerRecoveryMs = null)
    {
        public double? BatteryDrainPerHour => Discharged && BatteryBefore is int before && BatteryAfter is int after &&
            before >= after && Duration.TotalMinutes >= 15 ? (before - after) / Duration.TotalHours : null;

        public TimeSpan Duration => DisplayOn >= DisplayOff ? DisplayOn - DisplayOff : TimeSpan.Zero;
    }
}
