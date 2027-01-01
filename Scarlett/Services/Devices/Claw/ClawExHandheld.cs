using Scarlett.Services.Power;
using System;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    internal sealed class ClawExHandheld : IHandheld
    {
        public string Name => ClawExModel.Name;
        public HandheldFamily Family => HandheldFamily.ClawEx;
        public bool Experimental => true;
        public string? OemSoftware => "MSI Center M";
        public IThermalControl? Thermal { get; } = new ClawExThermal();
        public IChargeLimit? ChargeLimit { get; } = new ClawExChargeLimit();
        public IGraphicsMemory? GraphicsMemory => null;
        public ISensorReadings? Sensors { get; } = new ClawExSensors();
        public IControllerPower? ControllerPower => null;
        public IPowerButton? PowerButton { get; } = new ClawExPowerButton();
        public IStickLighting? Lighting { get; } = new ClawExLighting();
        public IPowerLight? PowerLight => null;
        public IControllerConfig? ControllerConfig => null;
        public IDeviceButtons? DeviceButtons => null;
        public IPowerLevels? PowerLevels => null;
    }

    internal sealed class ClawExThermal : IThermalControl
    {
        public bool Available => true;
        public (string Id, string Mode, string Key)[] Choices => LegionFanChoices.For(false);
        public string Normalize(string? id) => LegionFanChoices.Normalize(id, false);
        public string KeyFor(string? id) => Array.Find(Choices, c => c.Id == Normalize(id)).Key;
        public string? UnsupportedReasonKey => !PowerService.ScarlettControl || !ClawExBridge.Ready ? "NeedsScarlettPerformanceControl" : null;
        public string DescriptionKey => "LegionFanModeFullSpeedOnlyDescription";
        public string? Set(string? id)
        {
            if (UnsupportedReasonKey != null) return L10n.Get(UnsupportedReasonKey);
            string choice = Normalize(id);
            bool auto = choice == Choices[0].Id;
            if (ClawExBridge.Call(auto ? "fan auto" : "fan high") != "ok") return "MSI Claw EX fan request was not confirmed.";
            SettingsStore.Data.FanMode = choice;
            SettingsStore.Save();
            return null;
        }
    }

    internal sealed class ClawExChargeLimit : IChargeLimit
    {
        public int[] Choices => new[] { 60, 80, 100 };
        public string? UnsupportedReasonKey => !PowerService.ScarlettControl || !ClawExBridge.Ready ? "NeedsScarlettPerformanceControl" : null;
        public bool Set(int percent, Action<bool> answered)
        {
            if (UnsupportedReasonKey != null || Array.IndexOf(Choices, percent) < 0) return false;
            _ = Task.Run(() => answered(ClawExBridge.Call($"charge {percent}") == "ok"));
            return true;
        }
    }

    internal sealed class ClawExSensors : ISensorReadings
    {
        private volatile int _temp;
        private long _readAt;
        private volatile bool _reading;
        public int? CpuTemperature
        {
            get
            {
                if (!ClawExBridge.Ready) return null;
                if (!_reading && Environment.TickCount64 - _readAt > 3000)
                {
                    _reading = true;
                    _ = Task.Run(() =>
                    {
                        try { _temp = int.TryParse(ClawExBridge.Call("temp"), out int t) ? t : 0; }
                        finally { _readAt = Environment.TickCount64; _reading = false; }
                    });
                }
                return _temp > 0 ? _temp : null;
            }
        }
        public int? GpuTemperature => null;
        public int? FanRpm => null;
    }
}

namespace Scarlett.Services.Devices
{
    // An untrusted power-event source: let the daemon verify it before keeping control of the button.
    internal sealed class ClawExPowerButton : IPowerButton
    {
        public bool CanRun => true;
        public bool? HasXboxButton => null;
        public bool NeedsTraceFamily => true;
        public double HintInset => 0.12;
        public HintSide HintEdgeSide => HintSide.Left;
        public string? NoteKey => "EnhancedSleepExperimentalNote";
        public string NeedsApprovalKey => "EnhancedSleepNeedsApprovalHandheld";
        public string SetUpDescriptionKey => "SetUpEnhancedSleepDescriptionHandheld";
    }
}
