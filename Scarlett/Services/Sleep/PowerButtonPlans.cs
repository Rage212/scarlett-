using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace Scarlett.Services.Sleep
{
    /// <summary>A plan's power button action on AC and on battery; null when it isn't known.</summary>
    internal readonly record struct ButtonAction(uint? Ac, uint? Dc);

    /// <summary>The Windows power plans, as far as the power button action goes.</summary>
    internal interface IPowerPlanStore
    {
        IReadOnlyList<Guid> Plans();
        Guid? ActivePlan();
        /// <summary>The plan's power button action (AC, DC), or null when it can't be read.</summary>
        (uint Ac, uint Dc)? Read(Guid plan);
        bool Write(Guid plan, uint ac, uint dc);
        /// <summary>Activate the plan again so a changed value takes effect.</summary>
        void Apply(Guid plan);
    }

    /// <summary>Where the original actions are kept while Scarlett owns the button.</summary>
    internal interface IPlanMarker
    {
        bool Exists { get; }
        /// <summary>The recorded originals; null when there is no marker, empty when it can't be read.</summary>
        Dictionary<Guid, ButtonAction>? Load();
        bool Save(IReadOnlyDictionary<Guid, ButtonAction> originals);
        void Delete();
    }

    /// <summary>
    /// Owning the power button: Windows must do nothing on a press so Scarlett can act on it. The setting lives in every
    /// power plan separately and Scarlett switches plans itself, so every plan is set to "Do nothing". The originals
    /// are written to a marker file before anything changes, so they can be put back after a crash, an update that
    /// killed both processes, or a restart. A marker that already exists keeps its originals: they were recorded
    /// before the last run changed anything. "Do nothing" is never recorded as an original (it is most likely left
    /// over from a run that lost its marker); a plan whose original isn't known goes back to Sleep.
    /// </summary>
    internal sealed class PowerButtonPlans
    {
        public const uint DoNothing = 0, Sleep = 1;
        public static readonly Guid ButtonsSubgroup = new("4f971e89-eebd-4455-a8de-9e59040e7347");
        public static readonly Guid PowerButtonAction = new("7648efa3-dd9c-4e3e-b566-50f929386280");

        private readonly IPowerPlanStore _store;
        private readonly IPlanMarker _marker;
        private readonly object _gate = new();

        public PowerButtonPlans(IPowerPlanStore store, IPlanMarker marker)
        {
            _store = store;
            _marker = marker;
        }

        public bool HasMarker => _marker.Exists;

        /// <summary>
        /// Record the originals of any plan not in the marker yet, then set every plan to "Do nothing". Safe to call
        /// again at any time (a new plan, another plan active). Returns whether the active plan is now Scarlett's.
        /// </summary>
        public bool Take()
        {
            lock (_gate)
            {
                var plans = _store.Plans();
                var originals = _marker.Load() ?? new Dictionary<Guid, ButtonAction>();
                bool added = false;
                foreach (var plan in plans)
                {
                    if (originals.ContainsKey(plan)) continue;
                    var now = _store.Read(plan);
                    originals[plan] = new ButtonAction(Original(now?.Ac), Original(now?.Dc));
                    added = true;
                    PowerButtonLog.Log($"plan {plan}: power button was AC {Describe(now?.Ac)}, DC {Describe(now?.Dc)}");
                }
                if ((added || !_marker.Exists) && !_marker.Save(originals))
                {
                    PowerButtonLog.Log("couldn't write the marker; leaving the power button alone");
                    return false;
                }

                var active = _store.ActivePlan();
                bool activeChanged = false;
                foreach (var plan in plans)
                {
                    if (_store.Read(plan) == (DoNothing, DoNothing)) continue;
                    if (_store.Write(plan, DoNothing, DoNothing))
                    {
                        if (plan == active) activeChanged = true;
                        PowerButtonLog.Log($"plan {plan}: power button set to do nothing");
                    }
                    else PowerButtonLog.Log($"plan {plan}: couldn't change the power button action");
                }
                if (activeChanged && active is Guid a) _store.Apply(a);
                return active is Guid current && _store.Read(current) == (DoNothing, DoNothing);
            }
        }

        /// <summary>
        /// Put the recorded originals back on every plan that still exists, apply the active plan, and delete the marker.
        /// Without a marker nothing happens. A marker that can't be read puts Sleep back on plans left at "Do nothing".
        /// </summary>
        public void Restore(string why)
        {
            lock (_gate)
            {
                var originals = _marker.Load();
                if (originals == null) return;
                PowerButtonLog.Log($"restoring the power button ({why})");
                var plans = _store.Plans();
                bool ok = true;
                if (originals.Count == 0)
                {
                    PowerButtonLog.Log("the marker has no originals; plans left at do nothing go back to sleep");
                    foreach (var plan in plans)
                    {
                        var now = _store.Read(plan);
                        if (now == null) continue;
                        uint ac = now.Value.Ac == DoNothing ? Sleep : now.Value.Ac, dc = now.Value.Dc == DoNothing ? Sleep : now.Value.Dc;
                        if ((ac, dc) != now.Value && !_store.Write(plan, ac, dc)) ok = false;
                    }
                }
                foreach (var (plan, original) in originals)
                {
                    if (!plans.Contains(plan)) { PowerButtonLog.Log($"plan {plan} no longer exists; skipped"); continue; }
                    uint ac = original.Ac ?? Sleep, dc = original.Dc ?? Sleep;
                    if (_store.Write(plan, ac, dc)) PowerButtonLog.Log($"plan {plan}: power button back to AC {ac}, DC {dc}");
                    else { ok = false; PowerButtonLog.Log($"plan {plan}: couldn't put the power button back"); }
                }
                if (_store.ActivePlan() is Guid active) _store.Apply(active);
                if (ok) _marker.Delete();
                else PowerButtonLog.Log("kept the marker to try again next time");
            }
        }

        private static uint? Original(uint? value) => value is null or DoNothing ? null : value;

        private static string Describe(uint? value) => value?.ToString() ?? "unknown";
    }

    /// <summary>The marker as a small JSON file, replaced atomically so a kill mid-write never leaves half a file.</summary>
    internal sealed class PlanMarkerFile : IPlanMarker
    {
        private readonly string _path;

        public PlanMarkerFile(string path) => _path = path;

        public bool Exists => File.Exists(_path);

        public Dictionary<Guid, ButtonAction>? Load()
        {
            if (!File.Exists(_path)) return null;
            var result = new Dictionary<Guid, ButtonAction>();
            try
            {
                if (JsonNode.Parse(File.ReadAllText(_path))?["plans"] is not JsonObject plans) return result;
                foreach (var (key, value) in plans)
                    if (Guid.TryParse(key, out var plan))
                        result[plan] = new ButtonAction(Number(value?["ac"]), Number(value?["dc"]));
            }
            catch (Exception ex) { PowerButtonLog.Log($"marker unreadable: {ex.Message}"); result.Clear(); }
            return result;
        }

        public bool Save(IReadOnlyDictionary<Guid, ButtonAction> originals)
        {
            try
            {
                var plans = new JsonObject();
                foreach (var (plan, action) in originals.OrderBy(p => p.Key))
                    plans[plan.ToString("D")] = new JsonObject { ["ac"] = action.Ac, ["dc"] = action.Dc };
                var root = new JsonObject { ["version"] = 1, ["saved"] = DateTime.UtcNow.ToString("O"), ["plans"] = plans };
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                string temp = _path + ".tmp";
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(root.ToJsonString());
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temp, _path, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                PowerButtonLog.Log($"marker write failed: {ex.Message}");
                return false;
            }
        }

        public void Delete()
        {
            try { File.Delete(_path); }
            catch (Exception ex) { PowerButtonLog.Log($"marker delete failed: {ex.Message}"); }
        }

        private static uint? Number(JsonNode? node)
        {
            try { return node?.GetValue<uint>(); }
            catch { return null; }
        }
    }
}
