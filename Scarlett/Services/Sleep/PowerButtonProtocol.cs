using System;
using System.Collections.Generic;
using System.Globalization;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// What Scarlett and the power button daemon say to each other over the pipe (one message per line), the daemon's
    /// command line, and the names both sides agree on.
    /// Daemon → Scarlett: <c>ready &lt;daemonPid&gt;</c> (on connect), <c>down</c>, <c>up &lt;holdMs&gt;</c>.
    /// Scarlett → daemon: <c>hello &lt;pid&gt;</c>, <c>ack</c> (Scarlett's UI thread took the press), <c>bye</c>,
    /// <c>ping</c> (answered with <c>pong</c> from the daemon's message loop, which proves the loop is alive).
    /// A hold longer than <see cref="LongHoldMs"/> is the firmware's force-off: the daemon sends no <c>up</c> for it
    /// and doesn't sleep.
    /// </summary>
    internal static class PowerButtonProtocol
    {
        public const string DaemonFlag = "--power-button-daemon";

        /// <summary>How long the daemon waits for Scarlett's ack before putting the device to sleep itself.</summary>
        public static readonly TimeSpan AckTimeout = TimeSpan.FromMilliseconds(500);

        /// <summary>A press held longer than this is the user forcing the device off, not a sleep press.</summary>
        public const long LongHoldMs = 3000;

        /// <summary>The marker with the plans' original power button actions, in the state folder.</summary>
        public const string MarkerFileName = "power-button-plans.json";

        /// <summary>Single-use flag written before the daemon restarts a crashed Scarlett: the window that was in front.</summary>
        public const string FrontFlagFileName = "power-button-front";

        /// <summary>
        /// In the state folder while download mode has (or may have) moved the desktop off the built-in panel onto the
        /// virtual display (<c>PanelOff</c>). While it is there, the daemon puts the layout back to built-in only
        /// before it acts on its own; Scarlett removes it once the virtual display is confirmed off.
        /// </summary>
        public const string PanelOffMarkerFileName = "panel-off";

        /// <summary>Held by the running daemon; also how Scarlett tells whether one is running.</summary>
        public const string MutexName = @"Local\Scarlett.PowerButton.Daemon";

        public static string PipeName(int sessionId) => $"Scarlett.PowerButton.{sessionId}";

        /// <summary>How often Scarlett pings the daemon, and how long without a pong (while awake) means it is hung.</summary>
        public static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(2), PongTimeout = TimeSpan.FromSeconds(6);

        /// <summary>The daemon's own watchdog: its message loop stamps a heartbeat this often, and trips after this long.</summary>
        public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(1), WatchdogLimit = TimeSpan.FromSeconds(8);

        /// <summary>Exit code of a daemon whose watchdog found its message loop stuck.</summary>
        public const int WatchdogExitCode = 4;

        public enum Kind { Unknown, Ready, Down, Up, Hello, Ack, Bye, Ping, Pong }

        public readonly record struct Message(Kind Kind, long Value = 0);

        public static string Ready(int daemonPid) => $"ready {daemonPid}";
        public const string Down = "down";
        public static string Up(long holdMs) => $"up {holdMs}";
        public static string Hello(int pid) => $"hello {pid}";
        public const string Ack = "ack";
        public const string Bye = "bye";
        public const string Ping = "ping";
        public const string Pong = "pong";

        public static Message Parse(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return default;
            var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string word = parts[0].ToLowerInvariant();
            long? number = parts.Length == 2 && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n : null;
            return (word, parts.Length, number) switch
            {
                ("down", 1, _) => new(Kind.Down),
                ("ack", 1, _) => new(Kind.Ack),
                ("bye", 1, _) => new(Kind.Bye),
                ("ping", 1, _) => new(Kind.Ping),
                ("pong", 1, _) => new(Kind.Pong),
                ("up", 2, long ms) => new(Kind.Up, ms),
                ("hello", 2, long pid) when pid > 0 && pid <= int.MaxValue => new(Kind.Hello, pid),
                ("ready", 2, long pid) when pid > 0 && pid <= int.MaxValue => new(Kind.Ready, pid),
                _ => default,
            };
        }

        /// <summary>Everything the daemon needs, so it doesn't have to ask Windows (or WinRT) at startup.</summary>
        public sealed record DaemonArgs(int ParentPid, string Aumid, string StateFolder, string? LogFile);

        public static IReadOnlyList<string> BuildArgs(DaemonArgs a)
        {
            var list = new List<string> { DaemonFlag, "--parent", a.ParentPid.ToString(CultureInfo.InvariantCulture), "--aumid", a.Aumid, "--state", a.StateFolder };
            if (a.LogFile != null) { list.Add("--log"); list.Add(a.LogFile); }
            return list;
        }

        public static bool IsDaemonLaunch(string[] args) => args.Length > 0 && args[0] == DaemonFlag;

        /// <summary>The daemon's arguments, or null when something required is missing.</summary>
        public static DaemonArgs? ParseArgs(IReadOnlyList<string> args)
        {
            if (args.Count == 0 || args[0] != DaemonFlag) return null;
            int? parent = null;
            string? aumid = null, state = null, log = null;
            for (int i = 1; i + 1 < args.Count; i += 2)
            {
                string value = args[i + 1];
                switch (args[i])
                {
                    case "--parent": if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p > 0) parent = p; break;
                    case "--aumid": aumid = value; break;
                    case "--state": state = value; break;
                    case "--log": log = value; break;
                }
            }
            if (parent is not int pid || string.IsNullOrWhiteSpace(aumid) || string.IsNullOrWhiteSpace(state)) return null;
            return new DaemonArgs(pid, aumid, state, string.IsNullOrWhiteSpace(log) ? null : log);
        }
    }
}
