using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>One running process, as far as following who started whom needs.</summary>
    /// <param name="Started">When it started (UTC), or null when Windows wouldn't say.</param>
    public sealed record ProcessEntry(uint Pid, uint ParentPid, string Name, DateTime? Started);

    /// <summary>
    /// The processes of one launch: the ones Scarlett knows are the title's, plus everything they start. A game added
    /// by hand is often started by something else (a small launcher that hands over and exits, a batch file, a
    /// shortcut), so the game is whatever that program started. Members that have exited are remembered, because
    /// Windows still names them as the parent of what they started.
    /// </summary>
    public sealed class ProcessFamily
    {
        /// <summary>Member process id → when it started (null when not known).</summary>
        private readonly Dictionary<uint, DateTime?> _members = new();

        public bool Contains(uint pid) => _members.ContainsKey(pid);

        public int Count => _members.Count;

        /// <summary>Add a process known to belong to the title.</summary>
        public void Add(uint pid, DateTime? started)
        {
            if (!_members.TryGetValue(pid, out var known) || known == null) _members[pid] = started;
        }

        /// <summary>
        /// Add every process started (directly or through others) by a member. Only processes that started after
        /// <paramref name="since"/> and no earlier than their parent count, so a process id Windows has handed to an
        /// unrelated program doesn't pull that program in. <paramref name="follow"/> rules out programs that are never
        /// part of a game (a browser a launcher opened, a crash reporter). <paramref name="alsoParents"/> are processes
        /// whose new children count although they aren't members themselves (a store client asked to start the game).
        /// Returns true when the family grew.
        /// </summary>
        public bool Grow(IReadOnlyList<ProcessEntry> processes, DateTime since, Func<ProcessEntry, bool> follow,
            IReadOnlyDictionary<uint, DateTime?>? alsoParents = null)
        {
            // A member's id now belongs to a process that started at another time: the member exited and Windows reused its
            // id. Forget it, so what the newcomer starts isn't taken for the title's.
            foreach (var process in processes)
                if (_members.TryGetValue(process.Pid, out var known) && known is DateTime was && process.Started is DateTime now
                    && Math.Abs((now - was).TotalSeconds) > 1)
                    _members.Remove(process.Pid);

            bool grew = false, added;
            do
            {
                added = false;
                foreach (var process in processes)
                {
                    if (_members.ContainsKey(process.Pid) || process.Started is not DateTime started || started < since) continue;
                    DateTime? parentStarted;
                    if (!_members.TryGetValue(process.ParentPid, out parentStarted)
                        && (alsoParents == null || !alsoParents.TryGetValue(process.ParentPid, out parentStarted))) continue;
                    if (parentStarted is DateTime parent && started < parent) continue;
                    if (!follow(process)) continue;
                    _members[process.Pid] = started;
                    added = grew = true;
                }
            } while (added);
            return grew;
        }
    }
}
