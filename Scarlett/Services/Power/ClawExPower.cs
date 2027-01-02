using Scarlett.Services.Devices;
using System;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    // No manufacturer presets are invented. Scarlett's six steps are custom sustained limits.
    internal sealed class ClawExPower : IPowerBackend
    {
        internal static ClawExPower? Detect() => ClawExModel.Current ? new ClawExPower() : null;
        public string DeviceName => ClawExModel.Name;
        public string OemSoftware => "MSI Center M";
        public int MinWatts => 8;
        public int MaxWatts => 35;
        public (string Name, int Watts)[] Presets => Array.ConvertAll(ClawExNativeRules.Watts,w => ($"{w} W",w));
        public TimeSpan Enforce => TimeSpan.FromSeconds(15);
        private volatile Task _pending = Task.CompletedTask;
        private volatile bool _confirmed;
        public bool Busy => !_pending.IsCompleted;
        public bool WritePending => Busy;
        public Task PendingWrite => _pending;
        public bool LimitConfirmed => _confirmed && ClawExBridge.Ready && !ClawExBridge.Endurance;
        public bool LimitUncertain => PowerService.ScarlettControl && !LimitConfirmed;
        public bool LowerDarkLimit => false;
        public double FrameResponseSeconds => 3;
        public string? Unavailable() => null; // actual firmware probe must pass before taking control
        public bool HelperOutdated => PowerService.ScarlettControl && !ClawExBridge.Ready;
        public void Apply(BoostLimits limits, PowerSource source, bool changed, int floor, string? level)
        {
            if (ClawExBridge.Endurance || Busy || !ClawExBridge.Ready || !PowerService.ScarlettControl || ClawTweaksIntegration.BlocksNative) return;
            var (pl1, pl2) = ClawExModel.Limits(limits.Steady, limits.Fast);
            _confirmed = false;
            _pending = Task.Run(() =>
            {
                _confirmed = ClawExBridge.Call($"power {pl1} {pl2}") == "ok";
                DebugLogger.Log($"[Claw EX] {pl1}/{pl2} W: {(_confirmed ? "verified" : "not confirmed")}");
            });
        }
        public void Restore() 
        {
            _confirmed = false;
            if (ClawExBridge.Ready) _pending = Task.Run(() => ClawExBridge.Call("restore"));
        }
        public void ControlChanged() => _confirmed = false;
        public void Woke() => _confirmed = false;
        public async Task<bool> SetOemSoftwareEnabledAsync(bool enabled, bool scarlett, string others, Action<string>? onStep = null)
        {
            bool ok = scarlett ? await ClawExBridge.StartAsync() : await Task.Run(() => ClawExBridge.Stop());
            if (ok)
            {
                onStep?.Invoke(scarlett ? "maker-off" : "maker-on");
                // The Claw has no OEM Game Bar slot switch in this backend.
                onStep?.Invoke("widget");
            }
            return ok;
        }
        public string? TakenBackReason() => ClawTweaksIntegration.BlocksNative ? "Claw Tweaks owns device control; uninstall it to use Scarlett hardware control"
            : ClawExBridge.ThirdPartyRunning ? "Another handheld control app is running"
            : !ClawExBridge.Ready ? "MSI Claw EX session helper is not running; select Scarlett again" : null;
        public bool OemSoftwareSwitchedOff() => false; // no persistent OEM startup changes
    }
}
