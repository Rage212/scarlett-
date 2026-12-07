using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// One setting in Windows' power plans, through powrprof: the power button action unless another is named (the
    /// hibernate timeout, see HibernateTimeoutPlans). Writing works unelevated; if Windows refuses a write anyway,
    /// powercfg is tried (it worked unelevated on the Ally).
    /// </summary>
    internal sealed class WindowsPowerPlans : IPowerPlanStore
    {
        private const uint AccessScheme = 16;
        private readonly Guid _subgroup, _setting;

        public WindowsPowerPlans() : this(PowerButtonPlans.ButtonsSubgroup, PowerButtonPlans.PowerButtonAction) { }

        public WindowsPowerPlans(Guid subgroup, Guid setting)
        {
            _subgroup = subgroup;
            _setting = setting;
        }

        public IReadOnlyList<Guid> Plans()
        {
            var plans = new List<Guid>();
            for (uint i = 0; ; i++)
            {
                var plan = Guid.Empty;
                uint size = 16;
                if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, i, ref plan, ref size) != 0) break;
                plans.Add(plan);
            }
            return plans;
        }

        public Guid? ActivePlan()
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var pointer) != 0 || pointer == IntPtr.Zero) return null;
            try { return Marshal.PtrToStructure<Guid>(pointer); }
            finally { LocalFree(pointer); }
        }

        public (uint Ac, uint Dc)? Read(Guid plan)
        {
            var sub = _subgroup;
            var setting = _setting;
            if (PowerReadACValueIndex(IntPtr.Zero, ref plan, ref sub, ref setting, out uint ac) != 0) return null;
            if (PowerReadDCValueIndex(IntPtr.Zero, ref plan, ref sub, ref setting, out uint dc) != 0) return null;
            return (ac, dc);
        }

        public bool Write(Guid plan, uint ac, uint dc)
        {
            var sub = _subgroup;
            var setting = _setting;
            uint acResult = PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref sub, ref setting, ac);
            uint dcResult = PowerWriteDCValueIndex(IntPtr.Zero, ref plan, ref sub, ref setting, dc);
            if (acResult == 0 && dcResult == 0) return true;
            PowerButtonLog.Log($"plan {plan}: powrprof refused the change ({acResult}/{dcResult}); trying powercfg");
            PowerCfg($"/setacvalueindex {plan} {sub} {setting} {ac}");
            PowerCfg($"/setdcvalueindex {plan} {sub} {setting} {dc}");
            return Read(plan) == (ac, dc);
        }

        public void Apply(Guid plan)
        {
            uint result = PowerSetActiveScheme(IntPtr.Zero, ref plan);
            if (result != 0) PowerButtonLog.Log($"couldn't apply plan {plan} ({result})");
        }

        private static void PowerCfg(string arguments)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo("powercfg.exe", arguments) { UseShellExecute = false, CreateNoWindow = true });
                if (p != null && !p.WaitForExit(5000)) PowerButtonLog.Log($"powercfg {arguments} didn't finish");
            }
            catch (Exception ex) { PowerButtonLog.Log($"powercfg failed: {ex.Message}"); }
        }

        [DllImport("powrprof.dll")] private static extern uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr subgroup, uint accessFlags, uint index, ref Guid buffer, ref uint bufferSize);
        [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
        [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    }
}
