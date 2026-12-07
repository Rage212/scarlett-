using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class HibernatePlannerTests
    {
        private static readonly DateTime Now = new(2026, 12, 6, 21, 0, 0, DateTimeKind.Local);
        private static readonly SleepRecord[] NoHistory = Array.Empty<SleepRecord>();

        private static SleepRecord Slept(DateTime start, double minutes, double? from = null, double? to = null, bool onBattery = true,
            bool wokeOnBattery = true, int timeoutSeconds = 0, bool hibernated = false) => new()
        {
            Start = start, Minutes = minutes, OnBattery = onBattery, WokeOnBattery = wokeOnBattery, StartPercent = from, EndPercent = to,
            TimeoutSeconds = timeoutSeconds, Hibernated = hibernated,
        };

        [Theory]
        [InlineData("off", "off")]
        [InlineData("standard", "standard")]
        [InlineData("adaptive", "adaptive")]
        [InlineData(null, "off")]
        [InlineData("", "off")]
        [InlineData("something newer", "off")]
        public void AnUnknownSavedChoiceIsOff(string? saved, string mode) => Assert.Equal(mode, HibernatePlanner.ModeFor(saved));

        [Fact]
        public void OffPlansNothing() => Assert.Null(HibernatePlanner.Plan("off", Now, true, 50, NoHistory));

        [Theory]
        [InlineData(true, 80.0)]
        [InlineData(false, 100.0)]
        [InlineData(true, 5.0)]
        public void StandardHibernatesSoonAfterStandbyWhateverTheBattery(bool onBattery, double percent)
        {
            var plan = HibernatePlanner.Plan("standard", Now, onBattery, percent, NoHistory)!.Value;
            // A sleep Scarlett starts: a minute of standby, plugged in too. One Windows starts by itself: five, on battery.
            Assert.Equal(60, plan.OwnSleepSeconds);
            Assert.True(plan.OwnSleepPluggedIn);
            Assert.Equal(300, plan.TimeoutSeconds);
        }

        [Fact]
        public void AdaptiveWithoutHistoryAllowsTheBudgetAtTheAssumedDrain()
        {
            var plan = HibernatePlanner.Plan("adaptive", Now, true, 80, NoHistory)!.Value;
            // 1% at 1.5%/h is 40 minutes; the largest step within that is 30.
            Assert.Equal(30 * 60, plan.TimeoutSeconds);
            // A sleep Scarlett starts gets the same, and plugged in Windows' own timeout stays.
            Assert.Equal(30 * 60, plan.OwnSleepSeconds);
            Assert.False(plan.OwnSleepPluggedIn);
        }

        [Fact]
        public void AdaptiveHibernatesSoonOnANearlyEmptyBattery()
        {
            static int OwnSleep(bool onBattery, double? percent) => HibernatePlanner.Plan("adaptive", Now, onBattery, percent, NoHistory)!.Value.OwnSleepSeconds;
            var empty = HibernatePlanner.Plan("adaptive", Now, true, 15, NoHistory)!.Value;
            Assert.Equal(HibernatePlanner.SoonSeconds, empty.OwnSleepSeconds);
            Assert.False(empty.OwnSleepPluggedIn);
            // The short timeout is only for the sleep itself: the everyday one stays minutes long.
            Assert.Equal(20 * 60, empty.TimeoutSeconds);
            Assert.Equal(20 * 60, OwnSleep(true, 16));
            // Plugged in, the battery is charging: standby is fine.
            Assert.Equal(20 * 60, OwnSleep(false, 10));
            // A battery that doesn't say how full it is can't be called empty.
            Assert.Equal(30 * 60, OwnSleep(true, null));
        }

        [Fact]
        public void AdaptiveHalvesStandbyOnALowBattery()
        {
            Assert.Equal(20 * 60, HibernatePlanner.Plan("adaptive", Now, true, 30, NoHistory)!.Value.TimeoutSeconds);
            Assert.Equal(30 * 60, HibernatePlanner.Plan("adaptive", Now, true, 31, NoHistory)!.Value.TimeoutSeconds);
        }

        [Fact]
        public void AdaptiveFollowsTheMeasuredDrain()
        {
            // Two hours of standby for 8%: 4%/h, so 1% lasts 15 minutes.
            var thirsty = new[] { Slept(Now.AddDays(-1).AddHours(-9), 120, from: 90, to: 82) };
            Assert.Equal(4.0, HibernatePlanner.DrainPerHour(thirsty)!.Value, 3);
            Assert.Equal(15 * 60, HibernatePlanner.Plan("adaptive", Now, true, 80, thirsty)!.Value.TimeoutSeconds);

            // Four hours for 2%: 0.5%/h, so 1% lasts two hours.
            var frugal = new[] { Slept(Now.AddDays(-1).AddHours(-9), 240, from: 90, to: 88) };
            Assert.Equal(120 * 60, HibernatePlanner.Plan("adaptive", Now, true, 80, frugal)!.Value.TimeoutSeconds);
            // Ten hours for 1%: the drain counts as 0.2%/h at least, and standby is capped at four hours.
            var sipping = new[] { Slept(Now.AddDays(-1).AddHours(-9), 600, from: 90, to: 89) };
            Assert.Equal(240 * 60, HibernatePlanner.Plan("adaptive", Now, true, 80, sipping)!.Value.TimeoutSeconds);
        }

        [Theory]
        [InlineData(0.5, 20)]   // 0.5% at the assumed 1.5%/h
        [InlineData(1.0, 30)]   // 40 minutes, the largest step within that
        [InlineData(2.0, 60)]   // 80
        [InlineData(3.0, 120)]
        [InlineData(5.0, 180)]  // 200
        public void TheBudgetSetsHowLongStandbyLasts(double budget, int standbyMinutes) =>
            Assert.Equal(standbyMinutes * 60, HibernatePlanner.Plan("adaptive", Now, true, 80, NoHistory, budget)!.Value.TimeoutSeconds);

        [Theory]
        [InlineData(null, 1.0)]
        [InlineData(0.0, 1.0)]
        [InlineData(-3.0, 1.0)]
        [InlineData(double.NaN, 1.0)]
        [InlineData(0.5, 0.5)]
        [InlineData(1.4, 1.0)]
        [InlineData(1.6, 2.0)]
        [InlineData(100.0, 5.0)]
        public void ASavedBudgetIsOneOfTheChoices(double? saved, double budget) => Assert.Equal(budget, HibernatePlanner.BudgetFor(saved));

        [Fact]
        public void TheDefaultBudgetIsAChoiceAndABiggerBudgetDoesNotChangeTheNightDefault()
        {
            Assert.Contains(HibernatePlanner.DefaultBudgetPercent, HibernatePlanner.Budgets);
            var night = new DateTime(2026, 12, 6, 23, 0, 0, DateTimeKind.Local);
            Assert.Equal(5 * 60, HibernatePlanner.Plan("adaptive", night, true, 80, NoHistory, 5)!.Value.TimeoutSeconds);
        }

        [Fact]
        public void DrainNeedsEnoughStandbyOnBattery()
        {
            Assert.Null(HibernatePlanner.DrainPerHour(NoHistory));
            // Too little standby time in total.
            Assert.Null(HibernatePlanner.DrainPerHour(new[] { Slept(Now.AddHours(-3), 60, from: 80, to: 78) }));
            // Sleeps that touched the charger, short blips and a hibernate after a minute say nothing about standby drain.
            var useless = new[]
            {
                Slept(Now.AddDays(-3), 300, from: 50, to: 90, wokeOnBattery: false),
                Slept(Now.AddDays(-2), 300, from: 50, to: 60, onBattery: false),
                Slept(Now.AddDays(-2), 10, from: 50, to: 49),
                Slept(Now.AddDays(-1), 600, from: 50, to: 50, timeoutSeconds: 60, hibernated: true),
                Slept(Now.AddDays(-1), 300, from: null, to: 40),
            };
            Assert.Null(HibernatePlanner.DrainPerHour(useless));
        }

        [Fact]
        public void ASleepThatHibernatedCountsItsStandbyPartOnly()
        {
            // Eight hours away, hibernated after the 2 h timeout: the 3% went in those 2 hours, not in 8.
            var history = new[] { Slept(Now.AddDays(-1), 480, from: 80, to: 77, timeoutSeconds: 7200, hibernated: true) };
            Assert.Equal(1.5, HibernatePlanner.DrainPerHour(history)!.Value, 3);
            // Hibernated before Scarlett's timeout (Windows decided): the standby part isn't known.
            var early = new[] { Slept(Now.AddDays(-1), 100, from: 80, to: 77, timeoutSeconds: 7200, hibernated: true) };
            Assert.Null(HibernatePlanner.DrainPerHour(early));
        }

        [Fact]
        public void UsuallyAwayForLongAroundThisTimeMeansAShortStandby()
        {
            var nights = Enumerable.Range(1, 5).Select(day => Slept(Now.AddDays(-day).AddMinutes(20), 480)).ToArray();
            Assert.Equal(HibernatePlanner.SleepHabit.LongAway, HibernatePlanner.Habit(nights, Now));
            Assert.Equal(HibernatePlanner.LongAwayMinutes * 60, HibernatePlanner.Plan("adaptive", Now, true, 80, nights)!.Value.TimeoutSeconds);
            // The same habit at another time of day says nothing about now.
            Assert.Equal(HibernatePlanner.SleepHabit.Unknown, HibernatePlanner.Habit(nights, Now.AddHours(-8)));
        }

        [Fact]
        public void UsuallyStraightBackAroundThisTimeGetsTheWholeBudgetAndNoMore()
        {
            var breaks = Enumerable.Range(1, 5).Select(day => Slept(Now.AddDays(-day).AddMinutes(-30), 10)).ToArray();
            Assert.Equal(HibernatePlanner.SleepHabit.QuickReturn, HibernatePlanner.Habit(breaks, Now));
            // The budget is the most a sleep costs: 40 minutes, the largest step within that.
            Assert.Equal(30 * 60, HibernatePlanner.Plan("adaptive", Now, true, 80, breaks)!.Value.TimeoutSeconds);
        }

        [Theory]
        [InlineData(21, 59, 30)]
        [InlineData(22, 0, 5)]
        [InlineData(23, 30, 5)]
        [InlineData(0, 10, 5)]
        [InlineData(4, 59, 5)]
        [InlineData(5, 0, 30)]
        [InlineData(13, 0, 30)]
        public void WithoutHabitsANightSleepCountsAsALongOne(int hour, int minute, int standbyMinutes)
        {
            var at = new DateTime(2026, 12, 6, hour, minute, 0, DateTimeKind.Local);
            Assert.Equal(standbyMinutes * 60, HibernatePlanner.Plan("adaptive", at, true, 80, NoHistory)!.Value.TimeoutSeconds);
        }

        [Fact]
        public void KnownHabitsAtNightOverrideTheNightDefault()
        {
            var night = new DateTime(2026, 12, 6, 23, 0, 0, DateTimeKind.Local);
            // Usually straight back at this hour: the whole budget, not the night's five minutes.
            var breaks = Enumerable.Range(1, 5).Select(day => Slept(night.AddDays(-day).AddMinutes(-30), 10)).ToArray();
            Assert.Equal(30 * 60, HibernatePlanner.Plan("adaptive", night, true, 80, breaks)!.Value.TimeoutSeconds);
            // Enough sleeps at this hour and no pattern in them: the plain budget.
            var mixed = Enumerable.Range(1, 6).Select(day => Slept(night.AddDays(-day), day % 2 == 0 ? 10 : 480)).ToArray();
            Assert.Equal(HibernatePlanner.SleepHabit.Mixed, HibernatePlanner.Habit(mixed, night));
            Assert.Equal(30 * 60, HibernatePlanner.Plan("adaptive", night, true, 80, mixed)!.Value.TimeoutSeconds);
            // Too few to go by: still the night default.
            var few = Enumerable.Range(1, 3).Select(day => Slept(night.AddDays(-day), 10)).ToArray();
            Assert.Equal(5 * 60, HibernatePlanner.Plan("adaptive", night, true, 80, few)!.Value.TimeoutSeconds);
        }

        [Fact]
        public void AHabitNeedsEnoughRecentSleepsAndIgnoresBlips()
        {
            var few = Enumerable.Range(1, 3).Select(day => Slept(Now.AddDays(-day), 480)).ToArray();
            Assert.Equal(HibernatePlanner.SleepHabit.Unknown, HibernatePlanner.Habit(few, Now));
            var old = Enumerable.Range(40, 5).Select(day => Slept(Now.AddDays(-day), 480)).ToArray();
            Assert.Equal(HibernatePlanner.SleepHabit.Unknown, HibernatePlanner.Habit(old, Now));
            var blips = Enumerable.Range(1, 6).Select(day => Slept(Now.AddDays(-day), 1)).ToArray();
            Assert.Equal(HibernatePlanner.SleepHabit.Unknown, HibernatePlanner.Habit(blips, Now));
            // Around midnight, yesterday's 23:50 is ten minutes away, not almost a day.
            var midnight = new DateTime(2026, 12, 6, 0, 10, 0, DateTimeKind.Local);
            var lateNights = Enumerable.Range(1, 4).Select(day => Slept(midnight.AddDays(-day).AddMinutes(-20), 480)).ToArray();
            Assert.Equal(HibernatePlanner.SleepHabit.LongAway, HibernatePlanner.Habit(lateNights, midnight));
        }

        [Theory]
        [InlineData(4.0, 5)]
        [InlineData(5.0, 5)]
        [InlineData(14.9, 10)]
        [InlineData(40.0, 30)]
        [InlineData(89.0, 60)]
        [InlineData(90.0, 90)]
        [InlineData(200.0, 180)]
        [InlineData(500.0, 240)]
        public void StandbyTimesSnapDownToAStep(double minutes, int step) => Assert.Equal(step, HibernatePlanner.Quantize(minutes));
    }

    public sealed class SleepEvidenceTests
    {
        [Fact]
        public void AHibernateIsAnEnteringSleepEventWithTargetStateFive()
        {
            const string hibernate = "<Event><EventData><Data Name='TargetState'>5</Data><Data Name='Reason'>7</Data></EventData></Event>";
            const string sleep = "<Event><EventData><Data Name=\"TargetState\">4</Data></EventData></Event>";
            Assert.True(SleepEvidence.Hibernated(hibernate));
            Assert.True(SleepEvidence.Hibernated(sleep + hibernate));
            Assert.False(SleepEvidence.Hibernated(sleep));
            Assert.False(SleepEvidence.Hibernated(""));
            Assert.Null(SleepEvidence.Hibernated(null));
        }

        [Fact]
        public void TheQueryAsksForEventsSinceTheSleepBegan()
        {
            string arguments = SleepEvidence.HibernateQueryArguments(new DateTime(2026, 12, 6, 20, 15, 30, DateTimeKind.Utc));
            Assert.Contains("EventID=42", arguments);
            Assert.Contains("Microsoft-Windows-Kernel-Power", arguments);
            Assert.Contains("@SystemTime>='2026-12-06T20:15:30.000Z'", arguments);
        }

        [Theory]
        [InlineData(0, 30.0, false)]
        [InlineData(2, 480.0, false)]   // a late beat or two around a real sleep
        [InlineData(2, 2.0, false)]
        [InlineData(3, 5.0, true)]      // a display timeout with the device awake
        [InlineData(60, 60.0, true)]    // download mode, dark for an hour
        [InlineData(10, 480.0, false)]  // ten minutes awake, then asleep all night
        public void ADarkScreenWithScarlettRunningIsNotASleep(int beats, double minutes, bool awake) =>
            Assert.Equal(awake, SleepEvidence.WasAwake(beats, minutes));
    }

    public sealed class SleepHistoryFileTests
    {
        [Fact]
        public void RecordsSurviveARoundTripAndOnlyTheNewestAreKept()
        {
            string path = Path.Combine(Path.GetTempPath(), "scarlett-tests-" + Guid.NewGuid().ToString("N"), SleepHistoryFile.FileName);
            try
            {
                var file = new SleepHistoryFile(path);
                Assert.Empty(file.Load());
                var start = new DateTime(2026, 12, 1, 22, 30, 0, DateTimeKind.Local);
                var records = Enumerable.Range(0, SleepHistoryFile.Keep + 5).Select(i => new SleepRecord
                {
                    Start = start.AddHours(i), Minutes = 10 + i, OnBattery = true, WokeOnBattery = i % 2 == 0,
                    StartPercent = 80, EndPercent = i == 0 ? null : 79.5, TimeoutSeconds = 1800, Hibernated = i % 3 == 0,
                }).ToList();
                Assert.True(file.Save(records));
                var loaded = file.Load();
                Assert.Equal(SleepHistoryFile.Keep, loaded.Count);
                Assert.Equal(records[5], loaded[0]);
                Assert.Equal(records[^1], loaded[^1]);
                Assert.Equal(start.AddHours(7), loaded[2].Start);
            }
            finally { try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { } }
        }

        [Fact]
        public void AFileThatCannotBeReadIsAnEmptyHistory()
        {
            string path = Path.Combine(Path.GetTempPath(), "scarlett-tests-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(path, "{ not json");
                Assert.Empty(new SleepHistoryFile(path).Load());
                File.WriteAllText(path, "{\"sleeps\":[{\"start\":\"nonsense\",\"minutes\":5},{\"minutes\":5},7]}");
                Assert.Empty(new SleepHistoryFile(path).Load());
            }
            finally { try { File.Delete(path); } catch { } }
        }
    }

    public sealed class HibernateTimeoutPlansTests
    {
        private static readonly Guid A = Guid.Parse("11111111-1111-1111-1111-111111111111"), B = Guid.Parse("22222222-2222-2222-2222-222222222222");

        private sealed class FakeStore : IPowerPlanStore
        {
            public readonly Dictionary<Guid, (uint Ac, uint Dc)> Values = new();
            public Guid? Active;
            public readonly List<Guid> Applied = new();
            public readonly HashSet<Guid> ReadOnly = new();
            public IReadOnlyList<Guid> Plans() => Values.Keys.ToList();
            public Guid? ActivePlan() => Active;
            public (uint Ac, uint Dc)? Read(Guid plan) => Values.TryGetValue(plan, out var v) ? v : null;
            public bool Write(Guid plan, uint ac, uint dc)
            {
                if (!Values.ContainsKey(plan) || ReadOnly.Contains(plan)) return false;
                Values[plan] = (ac, dc);
                return true;
            }
            public void Apply(Guid plan) => Applied.Add(plan);
        }

        private sealed class FakeMarker : IPlanMarker
        {
            public Dictionary<Guid, ButtonAction>? Saved;
            public bool CanSave = true;
            public bool Exists => Saved != null;
            public Dictionary<Guid, ButtonAction>? Load() => Saved == null ? null : new(Saved);
            public bool Save(IReadOnlyDictionary<Guid, ButtonAction> originals)
            {
                if (!CanSave) return false;
                Saved = originals.ToDictionary(p => p.Key, p => p.Value);
                return true;
            }
            public void Delete() => Saved = null;
        }

        private static (HibernateTimeoutPlans Plans, FakeStore Store, FakeMarker Marker) Setup()
        {
            var store = new FakeStore { Active = A };
            store.Values[A] = (0, 10800);
            store.Values[B] = (0, 0);
            var marker = new FakeMarker();
            return (new HibernateTimeoutPlans(store, marker), store, marker);
        }

        [Fact]
        public void SetWritesTheBatteryTimeoutOnEveryPlanAndLeavesPluggedInAlone()
        {
            var (plans, store, marker) = Setup();
            store.Values[A] = (600, 10800);
            Assert.True(plans.Set(1800));
            Assert.Equal((600u, 1800u), store.Values[A]);
            Assert.Equal((0u, 1800u), store.Values[B]);
            Assert.Equal(new[] { A }, store.Applied);
            Assert.Equal(new ButtonAction(600, 10800), marker.Saved![A]);
            Assert.Equal(new ButtonAction(0, 0), marker.Saved[B]);
        }

        [Fact]
        public void ASecondSetKeepsTheFirstOriginalsAndOnlyAppliesAChange()
        {
            var (plans, store, marker) = Setup();
            Assert.True(plans.Set(1800));
            Assert.True(plans.Set(1800));
            Assert.Single(store.Applied);
            Assert.True(plans.Set(600));
            Assert.Equal(2, store.Applied.Count);
            Assert.Equal(new ButtonAction(0, 10800), marker.Saved![A]);
            Assert.Equal((0u, 600u), store.Values[A]);
        }

        [Fact]
        public void RestorePutsTheOriginalsBackAndDeletesTheMarker()
        {
            var (plans, store, marker) = Setup();
            plans.Set(1800);
            plans.Restore("test");
            Assert.Equal((0u, 10800u), store.Values[A]);
            Assert.Equal((0u, 0u), store.Values[B]);
            Assert.False(plans.HasMarker);
            // Nothing to do without a marker.
            store.Values[A] = (0, 42);
            plans.Restore("again");
            Assert.Equal((0u, 42u), store.Values[A]);
        }

        [Fact]
        public void SetWritesThePluggedInTimeoutWhenAskedAndTakesItBackWhenNot()
        {
            var (plans, store, marker) = Setup();
            store.Values[A] = (600, 10800);
            Assert.True(plans.Set(60, 60));
            Assert.Equal((60u, 60u), store.Values[A]);
            Assert.Equal((60u, 60u), store.Values[B]);
            Assert.Equal(new ButtonAction(600, 10800), marker.Saved![A]);
            // The sleep is over: the everyday timeout on battery, the plan's own plugged in.
            Assert.True(plans.Set(300));
            Assert.Equal((600u, 300u), store.Values[A]);
            Assert.Equal((0u, 300u), store.Values[B]);
            Assert.Equal(2, store.Applied.Count);
        }

        [Fact]
        public void RestorePutsThePluggedInOriginalBackToo()
        {
            var (plans, store, _) = Setup();
            store.Values[A] = (600, 10800);
            plans.Set(60, 60);
            plans.Restore("test");
            Assert.Equal((600u, 10800u), store.Values[A]);
            Assert.Equal((0u, 0u), store.Values[B]);
            Assert.False(plans.HasMarker);
        }

        [Fact]
        public void SetFailsWhenTheActivePlanDidNotTakeThePluggedInTimeout()
        {
            var (plans, store, _) = Setup();
            store.ReadOnly.Add(A);
            Assert.False(plans.Set(60, 60));
        }

        [Fact]
        public void WithoutAMarkerNothingIsChanged()
        {
            var (plans, store, marker) = Setup();
            marker.CanSave = false;
            Assert.False(plans.Set(1800));
            Assert.Equal((0u, 10800u), store.Values[A]);
            Assert.Empty(store.Applied);
        }

        [Fact]
        public void APlanThatCannotBeRestoredKeepsTheMarkerForNextTime()
        {
            var (plans, store, _) = Setup();
            plans.Set(1800);
            store.ReadOnly.Add(B);
            plans.Restore("test");
            Assert.Equal((0u, 10800u), store.Values[A]);
            Assert.True(plans.HasMarker);
            store.ReadOnly.Clear();
            plans.Restore("again");
            Assert.Equal((0u, 0u), store.Values[B]);
            Assert.False(plans.HasMarker);
        }

        [Fact]
        public void APlanAddedLaterGetsTheTimeoutAndItsOwnOriginal()
        {
            var (plans, store, marker) = Setup();
            plans.Set(1800);
            var c = Guid.Parse("33333333-3333-3333-3333-333333333333");
            store.Values[c] = (0, 7200);
            Assert.True(plans.Set(1800));
            Assert.Equal((0u, 1800u), store.Values[c]);
            Assert.Equal(new ButtonAction(0, 7200), marker.Saved![c]);
            Assert.Equal(new ButtonAction(0, 10800), marker.Saved[A]);
        }
    }
}
