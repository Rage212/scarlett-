using System;
using System.Collections.Generic;

namespace Scarlett.Services.Sleep
{
    /// <summary>Where the daemon hears the power button: raw input (the HID button on the Xbox Allys) or the kernel's power events.</summary>
    internal enum PowerButtonSource { None, Hid, Trace }

    /// <summary>
    /// What the daemon is doing about the button (<see cref="PowerButtonProtocol.StateFileName"/>). Hid and Trace: it owns
    /// the button (the plans say "Do nothing") and hears it that way. Listening: Windows keeps its own action while the
    /// trace runs, waiting for the first power-button sleep or wake to prove it can hear the button. NoAccess: not owning,
    /// the trace couldn't start because access was denied. Failed: not owning, the trace failed for another reason.
    /// </summary>
    internal enum PowerButtonDaemonState { Unknown, Hid, Trace, Listening, NoAccess, Failed }

    internal enum OwnershipCommand
    {
        /// <summary>Set the plans to "Do nothing" (again).</summary>
        TakePlans,
        /// <summary>Give the button back to Windows.</summary>
        RestorePlans,
        StartTrace,
        StopTrace,
        /// <summary>Tell Scarlett the button went down.</summary>
        ForwardDown,
        /// <summary>Tell Scarlett the button was released after <see cref="OwnershipAction.Value"/> ms (or sleep if it doesn't answer).</summary>
        ForwardRelease,
        /// <summary>
        /// Remember the source in <see cref="OwnershipAction.Value"/> (a <see cref="PowerButtonSource"/>) for later starts;
        /// None forgets the saved one.
        /// </summary>
        SaveHeard,
        Log,
    }

    internal readonly record struct OwnershipAction(OwnershipCommand Command, long Value = 0, string? Text = null)
    {
        public override string ToString() => Command switch
        {
            OwnershipCommand.Log => $"Log: {Text}",
            OwnershipCommand.ForwardRelease => $"ForwardRelease({Value})",
            OwnershipCommand.SaveHeard => $"SaveHeard({(PowerButtonSource)Value})",
            _ => Command.ToString(),
        };
    }

    /// <summary>
    /// The wake press guard for presses heard through the trace. The press that wakes the device must never be taken as
    /// a request to sleep again, and trace events arrive late and on their own thread, so the decision is made from the
    /// event's own time stamp: a press is refused while the screen is off (it is the waking press, or the screen-on
    /// notice hasn't come yet), or when it happened before the last screen-on or resume plus <see cref="GuardMs"/>.
    /// All times in milliseconds on one clock (the performance counter).
    /// </summary>
    internal sealed class TracePressGuard
    {
        public const long GuardMs = 1500;

        private long _awakeSince = long.MinValue / 2;

        public bool DisplayOn { get; private set; } = true;

        /// <summary>GUID_CONSOLE_DISPLAY_STATE: off (false), on or dimmed (true).</summary>
        public void OnDisplay(bool on, long nowMs)
        {
            if (on && !DisplayOn) _awakeSince = Math.Max(_awakeSince, nowMs);
            DisplayOn = on;
        }

        public void OnResume(long nowMs) => _awakeSince = Math.Max(_awakeSince, nowMs);

        /// <summary>Why a press with this time stamp is refused, or null when it is a real press.</summary>
        public string? Reject(long eventMs)
        {
            if (!DisplayOn) return "the screen is off (the press that wakes the device)";
            if (eventMs < _awakeSince + GuardMs) return "it came with the device waking up";
            return null;
        }
    }

    /// <summary>
    /// Who owns the power button, as a pure state machine; <see cref="PowerButtonDaemon"/> is the shell that runs the
    /// commands. The rule it exists for: the plans never say "Do nothing" while the daemon has no working way to hear
    /// the button.
    /// A trusted model (an Xbox Ally, whose button is a HID button raw input sees) owns the button from the start through
    /// HID, as 0.2.0 did. Any other model starts listening: Windows keeps its own action, and raw input and the trace
    /// both listen. A press heard then is only evidence (Windows is handling it): it is saved, and from then on the
    /// daemon owns the button through that source. HID wins over the trace. A saved source is honoured on later starts:
    /// HID takes the button at once, the trace takes it once the session runs. Losing the trace while owning through it
    /// gives the button straight back to Windows. So does a press (555) whose power action can't be read: the trace
    /// can't tell presses apart then, so the saved source is forgotten and the trace isn't used again by this daemon.
    /// Every input returns the commands to run, in order. Times are milliseconds on the performance counter.
    /// </summary>
    internal sealed class PowerButtonOwnership
    {
        /// <summary>A HID press this soon after a trace press is the same press, already handled.</summary>
        public const long SamePressMs = 1000;

        /// <summary>Kernel-Power's "entering Modern Standby" (507 is leaving it); see <c>PowerButtonTrace</c>.</summary>
        public const ushort StandbyEnterId = 506;

        public enum HidEdge { Down, Up, LongHold }

        private readonly bool _trusted, _ignoreHid, _verifyTrace;
        private const long TrialMs = 30_000;
        private long _trialExpires;
        private readonly List<OwnershipAction> _out = new();
        private PowerButtonSource _heard;
        private TraceFailure _traceFailure = TraceFailure.NotStarted;
        private long _takenAtMs = long.MaxValue;
        private long _lastTracePressMs = long.MinValue / 2;
        private bool _swallowHidUp, _loggedHid, _loggedTrace, _loggedIgnoredHid;
        // A 555 came without a readable power action: the trace can't hear presses, so it is never used again.
        private bool _traceUnusable;

        public enum TraceFailure { None, NotStarted, AccessDenied, Other }

        /// <param name="trusted">The model's button is known to be a HID button (an Xbox Ally).</param>
        /// <param name="ignoreHid">Developer override: act as an untrusted model and never use raw input.</param>
        /// <param name="saved">The source a previous run heard the button through.</param>
        public PowerButtonOwnership(bool trusted, bool ignoreHid, PowerButtonSource saved, bool verifyTrace = false)
        {
            _trusted = trusted && !ignoreHid;
            _ignoreHid = ignoreHid;
            _verifyTrace = verifyTrace;
            _heard = ignoreHid && saved == PowerButtonSource.Hid ? PowerButtonSource.None : saved;
        }

        public PowerButtonSource Owner { get; private set; }
        public bool TraceRunning { get; private set; }
        public bool Trusted => _trusted;
        public TracePressGuard Guard { get; } = new();

        /// <summary>Whether trace presses must arrive quickly (owning through the trace with the screen on).</summary>
        public bool WantsFastFlush => Owner == PowerButtonSource.Trace && TraceRunning && Guard.DisplayOn;

        public PowerButtonDaemonState State => Owner switch
        {
            PowerButtonSource.Hid => PowerButtonDaemonState.Hid,
            PowerButtonSource.Trace => _trialExpires != 0 ? PowerButtonDaemonState.Listening : PowerButtonDaemonState.Trace,
            _ when TraceRunning => PowerButtonDaemonState.Listening,
            _ => _traceFailure == TraceFailure.AccessDenied ? PowerButtonDaemonState.NoAccess : PowerButtonDaemonState.Failed,
        };

        // ── Inputs ────────────────────────────────────────────────────────

        public IReadOnlyList<OwnershipAction> Start(long nowMs)
        {
            _out.Clear();
            if (_trusted)
            {
                Log("trusted model: the button is a HID button; taking it now (raw input only, no trace)");
                Own(PowerButtonSource.Hid, nowMs);
            }
            else if (_heard == PowerButtonSource.Hid)
            {
                Log("an earlier run heard the button through raw input; taking it now (raw input only)");
                Own(PowerButtonSource.Hid, nowMs);
            }
            else
            {
                Log(_heard == PowerButtonSource.Trace
                    ? "an earlier run heard the button through the trace; Windows keeps it until the trace runs"
                    : "listening first: Windows keeps the power button until a press is heard");
                // A previous daemon may have left the plans taken: Windows gets the button back before anything else.
                Emit(OwnershipCommand.RestorePlans, text: "nobody can hear the button yet");
                Emit(OwnershipCommand.StartTrace);
            }
            return Result();
        }

        public IReadOnlyList<OwnershipAction> TraceStarted(long nowMs)
        {
            _out.Clear();
            TraceRunning = true;
            _traceFailure = TraceFailure.None;
            if (Owner == PowerButtonSource.Hid) StopTraceIfRunning(); // not needed any more
            else if (_traceUnusable) StopTraceIfRunning(); // it couldn't read a press before
            else if (Owner == PowerButtonSource.None && _heard == PowerButtonSource.Trace)
            {
                Log("trace running; it heard the button before, so taking the button");
                Own(PowerButtonSource.Trace, nowMs);
            }
            else if (Owner == PowerButtonSource.None) Log("trace running; listening for the first power-button sleep or wake");
            return Result();
        }

        public IReadOnlyList<OwnershipAction> TraceFailed(bool accessDenied)
        {
            _out.Clear();
            var failure = accessDenied ? TraceFailure.AccessDenied : TraceFailure.Other;
            TraceRunning = false;
            if (Owner == PowerButtonSource.Trace)
            {
                // Can't happen through the daemon (a start is only tried while no trace runs), but the rule holds regardless.
                Owner = PowerButtonSource.None;
                _trialExpires = 0;
                _takenAtMs = long.MaxValue;
                Emit(OwnershipCommand.RestorePlans, text: "the power button trace failed");
            }
            if (failure != _traceFailure)
                Log(accessDenied
                    ? "the trace isn't allowed (access denied); Windows keeps the power button, raw input still listens"
                    : "the trace couldn't start; Windows keeps the power button, raw input still listens");
            _traceFailure = failure;
            return Result();
        }

        /// <summary>The running session stopped delivering (not through <see cref="OwnershipCommand.StopTrace"/>).</summary>
        public IReadOnlyList<OwnershipAction> TraceEnded()
        {
            _out.Clear();
            if (!TraceRunning) return Result(); // stopped on purpose, or an old session
            TraceRunning = false;
            _traceFailure = TraceFailure.Other;
            if (Owner == PowerButtonSource.Trace)
            {
                Owner = PowerButtonSource.None;
                _trialExpires = 0;
                _takenAtMs = long.MaxValue;
                Log("lost the trace while it had the button: giving the button back to Windows");
                Emit(OwnershipCommand.RestorePlans, text: "the power button trace stopped");
            }
            else Log("the trace stopped");
            return Result();
        }

        /// <summary>The 60 s recheck: keep the plans taken while owning, and try the trace again while it isn't running.</summary>
        public IReadOnlyList<OwnershipAction> Recheck()
        {
            _out.Clear();
            if (Owner != PowerButtonSource.None) Emit(OwnershipCommand.TakePlans);
            else if (!_trusted && !TraceRunning && !_traceUnusable) Emit(OwnershipCommand.StartTrace);
            return Result();
        }

        /// <summary>Another plan became active or a plan changed: re-apply only while owning.</summary>
        public IReadOnlyList<OwnershipAction> PlansChanged()
        {
            _out.Clear();
            if (Owner != PowerButtonSource.None) Emit(OwnershipCommand.TakePlans);
            return Result();
        }

        /// <param name="justResumed">Within the daemon's resume guard (the 0.2.0 rule for HID presses).</param>
        public IReadOnlyList<OwnershipAction> Hid(HidEdge edge, long heldMs, bool justResumed, long nowMs)
        {
            _out.Clear();
            if (_ignoreHid)
            {
                if (!_loggedIgnoredHid) Log("a power button HID report was ignored (developer override: trace only)");
                _loggedIgnoredHid = true;
                return Result();
            }
            switch (edge)
            {
                case HidEdge.Down:
                    if (Owner == PowerButtonSource.None)
                    {
                        // Windows is handling this press: evidence only, and its release isn't a press for Scarlett.
                        _swallowHidUp = true;
                        FirstHid("heard the button through raw input while Windows had it; taking the button through raw input");
                        _heard = PowerButtonSource.Hid;
                        Emit(OwnershipCommand.SaveHeard, (long)PowerButtonSource.Hid);
                        StopTraceIfRunning();
                        Own(PowerButtonSource.Hid, nowMs);
                    }
                    else if (Owner == PowerButtonSource.Trace)
                    {
                        FirstHid("heard the button through raw input while the trace had it; switching to raw input");
                        _heard = PowerButtonSource.Hid;
                        Emit(OwnershipCommand.SaveHeard, (long)PowerButtonSource.Hid);
                        StopTraceIfRunning();
                        Owner = PowerButtonSource.Hid;
                        _trialExpires = 0;
                        if (nowMs - _lastTracePressMs < SamePressMs)
                        {
                            _swallowHidUp = true;
                            Log("this press was already handled through the trace");
                        }
                        else if (justResumed) Log("button ignored: the device has only just woken");
                        else Emit(OwnershipCommand.ForwardDown);
                    }
                    else if (justResumed) Log("button ignored: the device has only just woken");
                    else
                    {
                        FirstHid("first press through raw input");
                        Emit(OwnershipCommand.ForwardDown);
                    }
                    break;
                case HidEdge.Up:
                    if (_swallowHidUp) { _swallowHidUp = false; break; }
                    if (Owner != PowerButtonSource.Hid) break;
                    if (justResumed) Log("button ignored: the device has only just woken");
                    else Emit(OwnershipCommand.ForwardRelease, heldMs);
                    break;
                case HidEdge.LongHold:
                    if (_swallowHidUp) { _swallowHidUp = false; break; }
                    if (Owner == PowerButtonSource.Hid && !justResumed) Log($"held for {heldMs} ms: the firmware's force-off, not a sleep press");
                    break;
            }
            return Result();
        }

        /// <summary>Event 506 or 507 (entering or leaving Modern Standby) with its Reason; 1 is the power button.</summary>
        public IReadOnlyList<OwnershipAction> TraceStandby(ushort eventId, uint? reason, long nowMs)
        {
            _out.Clear();
            if (reason != 1 || !TraceRunning || Owner != PowerButtonSource.None || _traceUnusable) return Result();
            if (_verifyTrace)
            {
                // 506/507 alone do not prove the 555 event needed once the Windows plan says Do nothing.
                // Only try after a button wake; if no usable press arrives in 30 seconds, restore the plan.
                if (eventId != 507) return Result();
                Log("button wake observed: trying trace ownership for 30 seconds; press again to confirm");
                _trialExpires = nowMs + TrialMs;
                Own(PowerButtonSource.Trace, nowMs);
                return Result();
            }
            _loggedTrace = true;
            Log($"heard the button through the trace (event {eventId}: Windows {(eventId == StandbyEnterId ? "slept" : "woke")} by the power button); taking the button through the trace");
            _heard = PowerButtonSource.Trace;
            Emit(OwnershipCommand.SaveHeard, (long)PowerButtonSource.Trace);
            Own(PowerButtonSource.Trace, nowMs);
            return Result();
        }

        /// <summary>
        /// Event 555 at <paramref name="eventMs"/>: a press, which Windows did nothing about when the power action is 0.
        /// Null is a power action that couldn't be read.
        /// </summary>
        public IReadOnlyList<OwnershipAction> TracePress(uint? powerAction, long eventMs, long nowMs)
        {
            _out.Clear();
            if (Owner != PowerButtonSource.Trace || !TraceRunning) return Result();
            if (_trialExpires != 0 && nowMs >= _trialExpires) { GiveUpTrace("the Claw trace verification expired"); return Result(); }
            if (powerAction is not uint action)
            {
                GiveUpTrace();
                return Result();
            }
            if (action != 0)
            {
                Log($"trace press ignored: Windows acted on it (power action {action})");
                return Result();
            }
            if (eventMs < _takenAtMs)
            {
                Log("trace press ignored: it happened before the button was taken");
                return Result();
            }
            if (Guard.Reject(eventMs) is string why)
            {
                Log($"trace press ignored: {why}");
                return Result();
            }
            if (_trialExpires != 0)
            {
                _trialExpires = 0;
                _heard = PowerButtonSource.Trace;
                Log("verified a usable power button press; keeping trace ownership");
                Emit(OwnershipCommand.SaveHeard, (long)PowerButtonSource.Trace);
            }
            if (!_loggedTrace) Log("first press through the trace");
            _loggedTrace = true;
            _lastTracePressMs = nowMs;
            // One event per press, no release: a short press.
            Emit(OwnershipCommand.ForwardDown);
            Emit(OwnershipCommand.ForwardRelease, 0);
            return Result();
        }

        /// <summary>Bounded trial for an unverified Claw power button; called by the daemon heartbeat.</summary>
        public IReadOnlyList<OwnershipAction> CheckTrial(long nowMs)
        {
            _out.Clear();
            if (_trialExpires != 0 && nowMs >= _trialExpires)
            {
                GiveUpTrace("no usable power button press arrived during the 30-second Claw trial");
            }
            return Result();
        }

        // ── Helpers ───────────────────────────────────────────────────────

        /// <summary>
        /// A press came through the trace but its power action couldn't be read, so no press can be told apart: give
        /// the button back to Windows, forget the saved source (a restart would take it again), and stop using the trace.
        /// </summary>
        private void GiveUpTrace(string why = "a power button press came through the trace without a readable power action")
        {
            Owner = PowerButtonSource.None;
            _trialExpires = 0;
            _takenAtMs = long.MaxValue;
            _traceUnusable = true;
            _traceFailure = TraceFailure.Other;
            Log(why + ": giving the button back to Windows, " +
                "forgetting the trace as the source, and not using the trace again until the daemon restarts");
            Emit(OwnershipCommand.RestorePlans, text: why);
            StopTraceIfRunning();
            _heard = PowerButtonSource.None;
            Emit(OwnershipCommand.SaveHeard, (long)PowerButtonSource.None);
        }

        private void Own(PowerButtonSource source, long nowMs)
        {
            Owner = source;
            _takenAtMs = nowMs;
            Emit(OwnershipCommand.TakePlans);
        }

        private void StopTraceIfRunning()
        {
            if (!TraceRunning) return;
            TraceRunning = false;
            Emit(OwnershipCommand.StopTrace);
        }

        private void FirstHid(string text)
        {
            if (!_loggedHid) Log(text);
            _loggedHid = true;
        }

        private void Log(string text) => Emit(OwnershipCommand.Log, text: text);

        private void Emit(OwnershipCommand command, long value = 0, string? text = null) => _out.Add(new OwnershipAction(command, value, text));

        private IReadOnlyList<OwnershipAction> Result() => _out.ToArray();

        // ── Files ─────────────────────────────────────────────────────────

        public static PowerButtonSource ParseSource(string? text) => text?.Trim().ToLowerInvariant() switch
        {
            "hid" => PowerButtonSource.Hid,
            "trace" => PowerButtonSource.Trace,
            _ => PowerButtonSource.None,
        };

        public static string SourceWord(PowerButtonSource source) => source == PowerButtonSource.Hid ? "hid" : source == PowerButtonSource.Trace ? "trace" : "";

        public static string StateWord(PowerButtonDaemonState state) => state switch
        {
            PowerButtonDaemonState.Hid => "hid",
            PowerButtonDaemonState.Trace => "trace",
            PowerButtonDaemonState.Listening => "listening",
            PowerButtonDaemonState.NoAccess => "no-access",
            PowerButtonDaemonState.Failed => "failed",
            _ => "",
        };

        public static PowerButtonDaemonState ParseState(string? text) => text?.Trim().ToLowerInvariant() switch
        {
            "hid" => PowerButtonDaemonState.Hid,
            "trace" => PowerButtonDaemonState.Trace,
            "listening" => PowerButtonDaemonState.Listening,
            "no-access" => PowerButtonDaemonState.NoAccess,
            "failed" => PowerButtonDaemonState.Failed,
            _ => PowerButtonDaemonState.Unknown,
        };

        /// <summary>The trust decision: only a known model with the Xbox button (and no developer override).</summary>
        public static bool IsTrusted(bool? modelHasXboxButton, bool traceOverride) => modelHasXboxButton == true && !traceOverride;
    }
}
