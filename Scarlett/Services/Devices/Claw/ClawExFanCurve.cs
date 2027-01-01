using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    internal sealed class ClawExFanCurve : IFanCurve
    {
        private readonly object _gate=new();
        private int _generation;
        private volatile bool _refused;
        public IReadOnlyList<int> Temperatures => ClawExNativeRules.Temperatures;
        public IReadOnlyList<int> Lowest => ClawExNativeRules.Minimum;
        public IReadOnlyList<int> Speeds => ClawExNativeRules.Fit(SettingsStore.Data.ClawFanCurve);
        public bool Changed => SettingsStore.Data.ClawFanCurve is { Count: 7 };
        public bool InUse => SettingsStore.Data.FanMode=="custom";
        public bool Refused => _refused;
        public void Step(int index,int dir) => Set(Speeds,index,Speeds[index]+Math.Sign(dir)*5);
        public bool Set(IReadOnlyList<int> from,int index,int speed)
        {
            var next=ClawExNativeRules.With(from,index,speed);
            if (Speeds.SequenceEqual(next)) return false;
            SettingsStore.Data.ClawFanCurve=next.ToList(); SettingsStore.Save();
            Schedule(); return true;
        }
        public void Reset()
        {
            SettingsStore.Data.ClawFanCurve=null; SettingsStore.Save(); Schedule();
        }
        // Serialize mode changes and delayed edits; an edit must never take over again after selection of Auto.
        internal string? Select(string mode)
        {
            lock(_gate)
            {
                Interlocked.Increment(ref _generation);
                if (!PowerService.ScarlettControl || !ClawExBridge.Ready) return L10n.Get("NeedsScarlettPerformanceControl");
                string command=mode=="custom"?"fan curve "+string.Join(",",Speeds):mode=="auto"?"fan auto":"fan high";
                bool ok=ClawExBridge.Call(command)=="ok";
                _refused=!ok && mode=="custom";
                if (!ok) return "MSI Claw EX fan request was not confirmed.";
                SettingsStore.Data.FanMode=mode; SettingsStore.Save();
                return null;
            }
        }
        private void Schedule()
        {
            int turn=Interlocked.Increment(ref _generation);
            _=Task.Run(async () =>
            {
                await Task.Delay(350);
                lock(_gate)
                {
                    if (turn!=_generation || !InUse || !PowerService.ScarlettControl || !ClawExBridge.Ready) return;
                    _refused=ClawExBridge.Call("fan curve "+string.Join(",",Speeds))!="ok";
                }
            });
        }
    }
}
