using System;
using System.Collections.Generic;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// The Hibernate setting's hand on Windows: the "hibernate after" timeout, which Windows itself counts down while the device
    /// is in standby (nothing of Scarlett's runs then). Like the power button action it lives in every power plan
    /// separately and Scarlett switches plans, so the on-battery value is written to every plan. The plugged-in value
    /// is only set when asked (standby costs no battery there) and is the plan's own otherwise. The originals go to a
    /// marker file before anything changes and are put back when Scarlett closes or the setting is switched off, or
    /// by the power button daemon or the next start when Scarlett didn't get to. A marker that already exists keeps
    /// its originals.
    /// </summary>
    internal sealed class HibernateTimeoutPlans
    {
        public static readonly Guid SleepSubgroup = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
        public static readonly Guid HibernateTimeout = new("9d7815a6-7ee4-497e-8888-515a05f02364");
        public const string MarkerFileName = "hibernate-timeout-plans.json";

        private readonly IPowerPlanStore _store;
        private readonly IPlanMarker _marker;
        private readonly object _gate = new();

        public HibernateTimeoutPlans(IPowerPlanStore store, IPlanMarker marker)
        {
            _store = store;
            _marker = marker;
        }

        public bool HasMarker => _marker.Exists;

        /// <summary>
        /// Record the originals of any plan not in the marker yet, then set every plan's on-battery timeout to
        /// <paramref name="seconds"/> and its plugged-in timeout to <paramref name="pluggedIn"/>, or back to the
        /// plan's own when that is null. Safe to call again at any time. Returns whether the active plan now has them.
        /// </summary>
        public bool Set(uint seconds, uint? pluggedIn = null)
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
                    originals[plan] = new ButtonAction(now?.Ac, now?.Dc);
                    added = true;
                    PowerButtonLog.Log($"plan {plan}: hibernate timeout was AC {Describe(now?.Ac)}, DC {Describe(now?.Dc)}");
                }
                if ((added || !_marker.Exists) && !_marker.Save(originals))
                {
                    PowerButtonLog.Log("couldn't write the hibernate marker; leaving the hibernate timeout alone");
                    return false;
                }

                var active = _store.ActivePlan();
                bool activeChanged = false;
                foreach (var plan in plans)
                {
                    if (_store.Read(plan) is not var (ac, dc)) continue;
                    uint wantAc = pluggedIn ?? originals[plan].Ac ?? ac;
                    if (dc == seconds && ac == wantAc) continue;
                    if (_store.Write(plan, wantAc, seconds))
                    {
                        if (plan == active) activeChanged = true;
                    }
                    else PowerButtonLog.Log($"plan {plan}: couldn't change the hibernate timeout");
                }
                if (activeChanged && active is Guid a) _store.Apply(a);
                return active is Guid current && _store.Read(current) is var (nowAc, nowDc)
                    && nowDc == seconds && (pluggedIn == null || nowAc == pluggedIn);
            }
        }

        /// <summary>
        /// Put the recorded originals back on every plan that still exists, apply the active plan, and delete the
        /// marker. Without a marker nothing happens. A value whose original wasn't readable is left as it is.
        /// </summary>
        public void Restore(string why)
        {
            lock (_gate)
            {
                var originals = _marker.Load();
                if (originals == null) return;
                PowerButtonLog.Log($"restoring the hibernate timeout ({why})");
                var plans = _store.Plans();
                bool ok = true;
                foreach (var (plan, original) in originals)
                {
                    if (!Contains(plans, plan)) continue;
                    if (_store.Read(plan) is not var (nowAc, nowDc)) continue;
                    uint ac = original.Ac ?? nowAc, dc = original.Dc ?? nowDc;
                    if (ac == nowAc && dc == nowDc) continue;
                    if (_store.Write(plan, ac, dc)) PowerButtonLog.Log($"plan {plan}: hibernate timeout back to AC {ac} s, DC {dc} s");
                    else { ok = false; PowerButtonLog.Log($"plan {plan}: couldn't put the hibernate timeout back"); }
                }
                if (_store.ActivePlan() is Guid active) _store.Apply(active);
                if (ok) _marker.Delete();
                else PowerButtonLog.Log("kept the hibernate marker to try again next time");
            }
        }

        private static bool Contains(IReadOnlyList<Guid> plans, Guid plan)
        {
            foreach (var p in plans) if (p == plan) return true;
            return false;
        }

        private static string Describe(uint? value) => value == null ? "unknown" : $"{value} s";
    }
}
