using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Models
{
    /// <summary>A game frozen by Quick Resume.</summary>
    public sealed class SuspendedGame
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>Process ids with their start times (so a reused id isn't mistaken for the game).</summary>
        public List<int> Pids { get; set; } = new();
        public List<long> Starts { get; set; } = new();
        public System.DateTime At { get; set; }
        /// <summary>Scarlett pressed Esc before suspending: press it again after resuming.</summary>
        public bool Paused { get; set; }
        /// <summary>Enhanced Sleep uses reversible handles owned by this Scarlett process.</summary>
        public bool EnhancedSleep { get; set; }
        public List<int> ResumedPids { get; set; } = new();
        public long FreedBytes { get; set; }
        /// <summary>Memory the game still holds while frozen (its commit), which counts against Windows' limit.</summary>
        public long CommitBytes { get; set; }
        /// <summary>A still of the game as it was left (shown on the "Switch to" cards).</summary>
        public string? Thumb { get; set; }
        /// <summary>A softly blurred copy of that still, used as Home's hero background.</summary>
        public string? HeroFrame { get; set; }
        /// <summary>Folder of numbered JPEGs: a few seconds of play from just before the game was left.</summary>
        public string? Clip { get; set; }

        internal bool TryResumeProcesses(Func<int, long, bool> sameProcess, Func<int, bool> resume)
        {
            bool allReleased = true;
            for (int i = 0; i < Pids.Count; i++)
            {
                int pid = Pids[i];
                if (ResumedPids.Contains(pid) || !sameProcess(pid, Starts.ElementAtOrDefault(i))) continue;
                if (resume(pid)) ResumedPids.Add(pid);
                else allReleased = false;
            }
            return allReleased;
        }

        internal HashSet<int> ResumedProcessIds(Func<int, long, bool> sameProcess) => Pids
            .Where((pid, i) => ResumedPids.Contains(pid) && sameProcess(pid, Starts.ElementAtOrDefault(i)))
            .ToHashSet();
    }
}
