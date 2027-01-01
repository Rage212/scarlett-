using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using static Scarlett.Services.Sleep.OwnershipCommand;
using Edge = Scarlett.Services.Sleep.PowerButtonOwnership.HidEdge;

namespace Scarlett.Tests
{
    /// <summary>
    /// Who owns the power button. The rule under test everywhere: the plans never say "Do nothing" while the daemon has
    /// no working way to hear the button (0.2.0 took them on every model and left the ROG Ally and Ally X with a dead button).
    /// </summary>
    public sealed class PowerButtonOwnershipTests
    {
        private static List<OwnershipCommand> Commands(IEnumerable<OwnershipAction> actions) =>
            actions.Where(a => a.Command != Log).Select(a => a.Command).ToList();

        private static PowerButtonOwnership Untrusted(PowerButtonSource saved = PowerButtonSource.None) => new(trusted: false, ignoreHid: false, saved);

        /// <summary>An untrusted model owning the button through the trace, taken at <paramref name="takenAt"/>.</summary>
        private static PowerButtonOwnership OwningTrace(long takenAt = 1000)
        {
            var o = Untrusted(PowerButtonSource.Trace);
            o.Start(0);
            Assert.Contains(TakePlans, Commands(o.TraceStarted(takenAt)));
            Assert.Equal(PowerButtonSource.Trace, o.Owner);
            return o;
        }

        private static PowerButtonOwnership ClawTrial()
        {
            var o = new PowerButtonOwnership(false, false, PowerButtonSource.None, verifyTrace: true);
            o.Start(0);
            o.TraceStarted(10);
            return o;
        }

        [Fact]
        public void ClawTraceRequiresWakeAndThenAUsablePressBeforeSaving()
        {
            var o = ClawTrial();
            Assert.Empty(Commands(o.TraceStandby(506, 1, 100)));
            Assert.Empty(Commands(o.TraceStandby(507, 12, 200)));
            Assert.Equal(new[] { TakePlans }, Commands(o.TraceStandby(507, 1, 5000)));
            Assert.Equal(PowerButtonDaemonState.Listening, o.State);
            o.Guard.OnResume(5000);
            Assert.Empty(Commands(o.TracePress(0, 5100, 5200)));
            Assert.Empty(Commands(o.TracePress(1, 8000, 8050)));
            Assert.Equal(new[] { SaveHeard, ForwardDown, ForwardRelease }, Commands(o.TracePress(0, 9000, 9080)));
            Assert.Equal(PowerButtonDaemonState.Trace, o.State);
            Assert.Empty(Commands(o.CheckTrial(40000)));
        }

        [Fact]
        public void ClawTraceTrialRestoresWindowsWhenNoPressArrives()
        {
            var o = ClawTrial();
            o.TraceStandby(507, 1, 5000);
            Assert.Empty(Commands(o.CheckTrial(34999)));
            Assert.Equal(new[] { RestorePlans, StopTrace, SaveHeard }, Commands(o.CheckTrial(35000)));
            Assert.Equal(PowerButtonSource.None, o.Owner);
            Assert.Equal(PowerButtonDaemonState.Failed, o.State);
            Assert.Empty(Commands(o.Recheck()));
        }

        [Fact]
        public void ClawTrialNeverHandlesALateOrUnreadablePress()
        {
            var o = ClawTrial();
            o.TraceStandby(507, 1, 5000);
            Assert.Equal(new[] { RestorePlans, StopTrace, SaveHeard }, Commands(o.TracePress(0, 34900, 35000)));
            o = ClawTrial();
            o.TraceStandby(507, 1, 5000);
            Assert.Equal(new[] { RestorePlans, StopTrace, SaveHeard }, Commands(o.TracePress(null, 9000, 9100)));
        }

        [Fact]
        public void TrustedModelTakesTheButtonAtStartThroughHidOnly()
        {
            var o = new PowerButtonOwnership(trusted: true, ignoreHid: false, PowerButtonSource.None);
            Assert.Equal(new[] { TakePlans }, Commands(o.Start(0)));
            Assert.Equal(PowerButtonDaemonState.Hid, o.State);
            Assert.Equal(new[] { ForwardDown }, Commands(o.Hid(Edge.Down, 0, false, 10)));
            var up = o.Hid(Edge.Up, 120, false, 130);
            Assert.Equal(new[] { ForwardRelease }, Commands(up));
            Assert.Equal(120, up.Single(a => a.Command == ForwardRelease).Value);
            Assert.Equal(new[] { TakePlans }, Commands(o.Recheck()));
            Assert.Equal(new[] { TakePlans }, Commands(o.PlansChanged()));
            Assert.False(o.WantsFastFlush);
        }

        [Fact]
        public void TrustedModelIgnoresASavedTraceSource()
        {
            var o = new PowerButtonOwnership(trusted: true, ignoreHid: false, PowerButtonSource.Trace);
            var start = Commands(o.Start(0));
            Assert.Equal(new[] { TakePlans }, start);
            Assert.DoesNotContain(StartTrace, start);
        }

        [Fact]
        public void TrustedModelKeepsTheResumeGuardForHidPresses()
        {
            var o = new PowerButtonOwnership(trusted: true, ignoreHid: false, PowerButtonSource.None);
            o.Start(0);
            Assert.Empty(Commands(o.Hid(Edge.Down, 0, justResumed: true, 10)));
            Assert.Empty(Commands(o.Hid(Edge.Up, 50, justResumed: true, 60)));
            Assert.Empty(Commands(o.Hid(Edge.LongHold, 4000, false, 5000)));
        }

        [Fact]
        public void UntrustedModelNeverTakesThePlansBeforeAPressIsHeard()
        {
            var o = Untrusted();
            var start = Commands(o.Start(0));
            Assert.Equal(new[] { RestorePlans, StartTrace }, start);
            Assert.DoesNotContain(TakePlans, Commands(o.TraceStarted(10)));
            Assert.Equal(PowerButtonDaemonState.Listening, o.State);
            Assert.Empty(Commands(o.Recheck()));
            Assert.Empty(Commands(o.PlansChanged()));
            // A 555 can't come while Windows has its own action, and if it did it isn't evidence or a press.
            Assert.Empty(Commands(o.TracePress(0, 100, 110)));
            // Standby for another reason (idle timeout 12) isn't the button.
            Assert.Empty(Commands(o.TraceStandby(506, 12, 200)));
            Assert.Equal(PowerButtonSource.None, o.Owner);
        }

        [Fact]
        public void HidPressHeardWhileListeningIsEvidenceNotAPress()
        {
            var o = Untrusted();
            o.Start(0);
            o.TraceStarted(10);
            var down = o.Hid(Edge.Down, 0, false, 100);
            var commands = Commands(down);
            Assert.Equal(new[] { SaveHeard, StopTrace, TakePlans }, commands);
            Assert.Equal((long)PowerButtonSource.Hid, down.Single(a => a.Command == SaveHeard).Value);
            Assert.Empty(Commands(o.Hid(Edge.Up, 150, false, 250))); // Windows handled this press
            Assert.Equal(PowerButtonDaemonState.Hid, o.State);
            Assert.Equal(new[] { ForwardDown }, Commands(o.Hid(Edge.Down, 0, false, 9000)));
            Assert.Equal(new[] { ForwardRelease }, Commands(o.Hid(Edge.Up, 100, false, 9100)));
        }

        [Fact]
        public void TraceSleepOrWakeHeardWhileListeningTakesTheButtonWithoutForwarding()
        {
            var o = Untrusted();
            o.Start(0);
            o.TraceStarted(10);
            var heard = o.TraceStandby(506, 1, 500);
            Assert.Equal(new[] { SaveHeard, TakePlans }, Commands(heard));
            Assert.Equal((long)PowerButtonSource.Trace, heard.Single(a => a.Command == SaveHeard).Value);
            Assert.Equal(PowerButtonDaemonState.Trace, o.State);
            // The waking press of that same sleep: a 507 is not a press, and nothing is forwarded.
            Assert.Empty(Commands(o.TraceStandby(507, 1, 5000)));
        }

        [Fact]
        public void HidWinsOverTheTraceWhileListening()
        {
            var o = Untrusted();
            o.Start(0);
            o.TraceStarted(10);
            Assert.Contains(StopTrace, Commands(o.Hid(Edge.Down, 0, false, 100)));
            o.Hid(Edge.Up, 100, false, 200);
            Assert.False(o.TraceRunning);
            // The trace's 506 for the same press, late, changes nothing.
            Assert.Empty(Commands(o.TraceStandby(506, 1, 1200)));
            Assert.Equal(PowerButtonSource.Hid, o.Owner);
            // Its end (asked for) changes nothing either.
            Assert.Empty(Commands(o.TraceEnded()));
            Assert.Equal(new[] { TakePlans }, Commands(o.Recheck()));
        }

        [Fact]
        public void SavedHidTakesAtOnceWithoutATrace()
        {
            var o = Untrusted(PowerButtonSource.Hid);
            Assert.Equal(new[] { TakePlans }, Commands(o.Start(0)));
            Assert.Equal(PowerButtonDaemonState.Hid, o.State);
        }

        [Fact]
        public void SavedTraceWithAccessDeniedNeverTakesThePlans()
        {
            var o = Untrusted(PowerButtonSource.Trace);
            Assert.Equal(new[] { RestorePlans, StartTrace }, Commands(o.Start(0)));
            Assert.Empty(Commands(o.TraceFailed(accessDenied: true)));
            Assert.Equal(PowerButtonDaemonState.NoAccess, o.State);
            Assert.Equal(new[] { StartTrace }, Commands(o.Recheck()));
            // The same answer again: no new log line (the log mustn't fill up once a minute).
            Assert.Empty(o.TraceFailed(accessDenied: true));
            Assert.Equal(PowerButtonSource.None, o.Owner);
            // Setup applied meanwhile: the trace starts, and only now is the button taken.
            Assert.Equal(new[] { TakePlans }, Commands(o.TraceStarted(70_000)));
            Assert.Equal(PowerButtonDaemonState.Trace, o.State);
        }

        [Fact]
        public void OtherTraceFailuresAreFailedNotNoAccess()
        {
            var o = Untrusted();
            o.Start(0);
            o.TraceFailed(accessDenied: false);
            Assert.Equal(PowerButtonDaemonState.Failed, o.State);
            // Raw input still listens and still proves the button.
            Assert.Contains(TakePlans, Commands(o.Hid(Edge.Down, 0, false, 100)));
            Assert.Equal(PowerButtonDaemonState.Hid, o.State);
        }

        [Fact]
        public void LosingTheTraceWhileOwningGivesTheButtonBack()
        {
            var o = OwningTrace();
            Assert.Equal(new[] { RestorePlans }, Commands(o.TraceEnded()));
            Assert.Equal(PowerButtonSource.None, o.Owner);
            Assert.Equal(PowerButtonDaemonState.Failed, o.State);
            // Presses still queued from the lost session do nothing.
            Assert.Empty(Commands(o.TracePress(0, 5000, 5000)));
            // The recheck tries the trace again instead of taking the plans.
            Assert.Equal(new[] { StartTrace }, Commands(o.Recheck()));
            Assert.Empty(Commands(o.PlansChanged()));
            Assert.Equal(new[] { TakePlans }, Commands(o.TraceStarted(60_000)));
        }

        [Fact]
        public void TracePressIsADownAndAZeroHoldRelease()
        {
            var o = OwningTrace(takenAt: 1000);
            var press = o.TracePress(0, 5000, 5080);
            Assert.Equal(new[] { ForwardDown, ForwardRelease }, Commands(press));
            Assert.Equal(0, press.Single(a => a.Command == ForwardRelease).Value);
            Assert.True(o.WantsFastFlush);
        }

        [Fact]
        public void TracePressWindowsActedOnIsIgnored()
        {
            var o = OwningTrace(takenAt: 1000);
            // Another power action isn't a "do nothing" press: logged, nothing else, and the button stays taken.
            var acted = o.TracePress(1, 9000, 9050);
            Assert.Empty(Commands(acted));
            Assert.Contains(acted, a => a.Command == Log);
            Assert.Equal(PowerButtonSource.Trace, o.Owner);
            Assert.Equal(new[] { ForwardDown, ForwardRelease }, Commands(o.TracePress(0, 10_000, 10_050)));
        }

        [Fact]
        public void UnreadableTracePressGivesTheButtonBackForGood()
        {
            var o = OwningTrace(takenAt: 1000);
            var unreadable = o.TracePress(null, 9000, 9050);
            var commands = Commands(unreadable);
            Assert.Equal(new[] { RestorePlans, StopTrace, SaveHeard }, commands);
            Assert.Equal((long)PowerButtonSource.None, unreadable.Single(a => a.Command == SaveHeard).Value);
            Assert.Contains(unreadable, a => a.Command == Log);
            Assert.Equal(PowerButtonSource.None, o.Owner);
            Assert.False(o.TraceRunning);
            Assert.Equal(PowerButtonDaemonState.Failed, o.State);
            Assert.False(o.WantsFastFlush);
            // Never through the trace again in this daemon: no restart on the recheck, no take on a 506 or a start.
            Assert.Empty(Commands(o.Recheck()));
            Assert.Empty(Commands(o.PlansChanged()));
            Assert.Empty(Commands(o.TraceStandby(506, 1, 20_000)));
            Assert.Equal(new[] { StopTrace }, Commands(o.TraceStarted(21_000)));
            Assert.Empty(Commands(o.TraceStandby(506, 1, 22_000)));
            Assert.Empty(Commands(o.TracePress(0, 23_000, 23_050)));
            Assert.Equal(PowerButtonSource.None, o.Owner);
            // Raw input still listens and can still take the button.
            Assert.Contains(TakePlans, Commands(o.Hid(Edge.Down, 0, false, 30_000)));
            Assert.Equal(PowerButtonSource.Hid, o.Owner);
        }

        [Fact]
        public void UnreadableTracePressWhileListeningChangesNothing()
        {
            var o = Untrusted();
            o.Start(0);
            o.TraceStarted(10);
            Assert.Empty(o.TracePress(null, 100, 110));
            Assert.Contains(TakePlans, Commands(o.TraceStandby(506, 1, 500)));
        }

        [Fact]
        public void TracePressFromBeforeTheButtonWasTakenIsIgnored()
        {
            var o = OwningTrace(takenAt: 1000);
            Assert.Empty(Commands(o.TracePress(0, 999, 1100)));
            Assert.Equal(new[] { ForwardDown, ForwardRelease }, Commands(o.TracePress(0, 1001, 1100)));
        }

        [Fact]
        public void WakePressGuardRefusesTracePressesAroundWaking()
        {
            var o = OwningTrace(takenAt: 1000);
            o.Guard.OnDisplay(false, 5000);
            Assert.False(o.WantsFastFlush);
            // Processed while the screen is still off: the press that wakes the device.
            Assert.Empty(Commands(o.TracePress(0, 5100, 5200)));
            o.Guard.OnDisplay(true, 6000);
            Assert.True(o.WantsFastFlush);
            // Processed after the screen-on notice: its time stamp is before it, or within the guard after it.
            Assert.Empty(Commands(o.TracePress(0, 5900, 6100)));
            Assert.Empty(Commands(o.TracePress(0, 6000 + TracePressGuard.GuardMs - 1, 7600)));
            Assert.Equal(new[] { ForwardDown, ForwardRelease }, Commands(o.TracePress(0, 6000 + TracePressGuard.GuardMs, 7600)));
        }

        [Fact]
        public void WakePressGuardCountsResumeToo()
        {
            var guard = new TracePressGuard();
            Assert.Null(guard.Reject(100));
            guard.OnResume(10_000);
            Assert.NotNull(guard.Reject(10_500));
            Assert.NotNull(guard.Reject(9_000));
            Assert.Null(guard.Reject(11_500));
            // Dimmed counts as on, and on while on is no new wake.
            guard.OnDisplay(true, 20_000);
            Assert.Null(guard.Reject(20_100));
        }

        [Fact]
        public void SwitchingFromTraceToHidDoesNotHandleOnePressTwice()
        {
            var o = OwningTrace(takenAt: 1000);
            Assert.Equal(new[] { ForwardDown, ForwardRelease }, Commands(o.TracePress(0, 20_000, 20_090)));
            // The same press's HID report, right after: switch, but it was handled already.
            var down = Commands(o.Hid(Edge.Down, 0, false, 20_100));
            Assert.Equal(new[] { SaveHeard, StopTrace }, down);
            Assert.Empty(Commands(o.Hid(Edge.Up, 120, false, 20_200)));
            Assert.Equal(PowerButtonSource.Hid, o.Owner);
            Assert.Equal(PowerButtonDaemonState.Hid, o.State);
            // A 555 still queued from the stopped trace does nothing.
            Assert.Empty(Commands(o.TracePress(0, 20_000, 20_300)));
            // The next press goes through HID once.
            Assert.Equal(new[] { ForwardDown }, Commands(o.Hid(Edge.Down, 0, false, 30_000)));
            Assert.Equal(new[] { ForwardRelease }, Commands(o.Hid(Edge.Up, 100, false, 30_100)));
        }

        [Fact]
        public void HidReportBeforeTheTraceEventSwitchesAndTheLateEventIsIgnored()
        {
            var o = OwningTrace(takenAt: 1000);
            var down = Commands(o.Hid(Edge.Down, 0, false, 40_000));
            Assert.Equal(new[] { SaveHeard, StopTrace, ForwardDown }, down);
            Assert.Empty(Commands(o.TracePress(0, 40_000, 40_100)));
            Assert.Equal(new[] { ForwardRelease }, Commands(o.Hid(Edge.Up, 100, false, 40_100)));
        }

        [Fact]
        public void DeveloperOverrideTreatsATrustedModelAsUntrustedAndIgnoresHid()
        {
            var o = new PowerButtonOwnership(trusted: true, ignoreHid: true, PowerButtonSource.Hid);
            Assert.False(o.Trusted);
            Assert.Equal(new[] { RestorePlans, StartTrace }, Commands(o.Start(0)));
            o.TraceStarted(10);
            Assert.Empty(Commands(o.Hid(Edge.Down, 0, false, 100)));
            Assert.Empty(Commands(o.Hid(Edge.Up, 100, false, 200)));
            Assert.Equal(PowerButtonDaemonState.Listening, o.State);
            Assert.Contains(TakePlans, Commands(o.TraceStandby(507, 1, 300)));
            Assert.Empty(Commands(o.Hid(Edge.Down, 0, false, 9000)));
            Assert.Equal(PowerButtonSource.Trace, o.Owner);
        }

        [Fact]
        public void TrustDecision()
        {
            Assert.True(PowerButtonOwnership.IsTrusted(true, traceOverride: false));
            Assert.False(PowerButtonOwnership.IsTrusted(false, traceOverride: false));
            Assert.False(PowerButtonOwnership.IsTrusted(null, traceOverride: false));
            Assert.False(PowerButtonOwnership.IsTrusted(true, traceOverride: true));
        }

        [Theory]
        [InlineData(false, false, (int)PowerButtonSource.None)]
        [InlineData(false, false, (int)PowerButtonSource.Hid)]
        [InlineData(false, false, (int)PowerButtonSource.Trace)]
        [InlineData(false, true, (int)PowerButtonSource.None)]
        [InlineData(false, true, (int)PowerButtonSource.Hid)]
        [InlineData(false, true, (int)PowerButtonSource.Trace)]
        [InlineData(true, false, (int)PowerButtonSource.None)]
        [InlineData(true, false, (int)PowerButtonSource.Hid)]
        [InlineData(true, false, (int)PowerButtonSource.Trace)]
        [InlineData(true, true, (int)PowerButtonSource.None)]
        [InlineData(true, true, (int)PowerButtonSource.Hid)]
        [InlineData(true, true, (int)PowerButtonSource.Trace)]
        public void TheRuleHoldsOverEverySequence(bool trusted, bool ignoreHid, int savedSource)
        {
            // Plans are only ever taken while a source is known to hear the button: owning HID, or owning a running trace.
            var random = new Random(55);
            for (int run = 0; run < 42; run++)
            {
                var o = new PowerButtonOwnership(trusted, ignoreHid, (PowerButtonSource)savedSource);
                bool taken = false;
                void Apply(IEnumerable<OwnershipAction> actions)
                {
                    foreach (var a in actions)
                        if (a.Command == TakePlans) taken = true;
                        else if (a.Command == RestorePlans) taken = false;
                }
                long now = 0;
                Apply(o.Start(now));
                for (int step = 0; step < 40; step++)
                {
                    now += random.Next(1, 3000);
                    switch (random.Next(10))
                    {
                        case 0: Apply(o.TraceRunning ? o.TraceEnded() : o.TraceStarted(now)); break;
                        case 1: Apply(o.TraceFailed(random.Next(2) == 0)); break;
                        case 2: Apply(o.Recheck()); break;
                        case 3: Apply(o.Hid((Edge)random.Next(3), random.Next(500), random.Next(5) == 0, now)); break;
                        case 4: Apply(o.TraceStandby((ushort)(506 + random.Next(2)), (uint)random.Next(3), now)); break;
                        case 5: Apply(o.TracePress(random.Next(20) == 0 ? (uint?)null : (uint)random.Next(2), now - random.Next(200), now)); break;
                        case 6: o.Guard.OnDisplay(random.Next(2) == 0, now); break;
                        case 7: Apply(o.PlansChanged()); break;
                        case 8: o.Guard.OnResume(now); break;
                        case 9: if (o.TraceRunning) Apply(o.TraceEnded()); break;
                    }
                    if (taken)
                        Assert.True(o.Owner == PowerButtonSource.Hid || (o.Owner == PowerButtonSource.Trace && o.TraceRunning),
                            $"run {run} step {step}: plans taken with owner {o.Owner}, trace running {o.TraceRunning}");
                }
            }
        }

        [Fact]
        public void FileWordsRoundTrip()
        {
            foreach (var source in new[] { PowerButtonSource.Hid, PowerButtonSource.Trace })
                Assert.Equal(source, PowerButtonOwnership.ParseSource(PowerButtonOwnership.SourceWord(source)));
            Assert.Equal(PowerButtonSource.None, PowerButtonOwnership.ParseSource("bogus"));
            Assert.Equal(PowerButtonSource.None, PowerButtonOwnership.ParseSource(null));
            Assert.Equal(PowerButtonSource.Trace, PowerButtonOwnership.ParseSource(" TRACE\n"));
            foreach (var state in new[] { PowerButtonDaemonState.Hid, PowerButtonDaemonState.Trace, PowerButtonDaemonState.Listening, PowerButtonDaemonState.NoAccess, PowerButtonDaemonState.Failed })
                Assert.Equal(state, PowerButtonOwnership.ParseState(PowerButtonOwnership.StateWord(state)));
            Assert.Equal("no-access", PowerButtonOwnership.StateWord(PowerButtonDaemonState.NoAccess));
        }

        [Fact]
        public void ReadsTheDaemonStateFile()
        {
            string folder = Path.Combine(Path.GetTempPath(), "scarlett-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                Assert.Equal(PowerButtonDaemonState.Unknown, PowerButtonProtocol.ReadDaemonState(folder));
                File.WriteAllText(Path.Combine(folder, PowerButtonProtocol.StateFileName), "no-access");
                Assert.Equal(PowerButtonDaemonState.NoAccess, PowerButtonProtocol.ReadDaemonState(folder));
                File.WriteAllText(Path.Combine(folder, PowerButtonProtocol.StateFileName), "listening\r\n");
                Assert.Equal(PowerButtonDaemonState.Listening, PowerButtonProtocol.ReadDaemonState(folder));
            }
            finally { Directory.Delete(folder, true); }
        }

        [Fact]
        public void AZeroHoldIsAShortPressForScarlett()
        {
            // A trace press reaches Scarlett as "up 0 <press>".
            Assert.Equal(new PowerButtonProtocol.Message(PowerButtonProtocol.Kind.Up, 0, 1), PowerButtonProtocol.Parse(PowerButtonProtocol.Up(0, 1)));
            Assert.Equal(SleepPressAction.Start, SleepModeDecision.ForPowerButton(SleepFlowState.Idle, 0, justWoke: false, sawScreenOff: false));
            Assert.Equal(SleepPressAction.LeaveDownloadMode, SleepModeDecision.ForPowerButton(SleepFlowState.DownloadDark, 0, false, false));
        }
    }
}
