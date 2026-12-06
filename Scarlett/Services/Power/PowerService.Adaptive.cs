using Scarlett.Models;
using System;
using System.Linq;

namespace Scarlett.Services.Power
{
    public static partial class PowerService
    {
        internal static readonly int[] AdaptiveFrameTargets = { 30, 40, 45, 60, 90, 120 };
        private static readonly AdaptivePowerPolicy AdaptivePolicy = new();
        private static AdaptivePowerProfile? _activeAdaptiveProfile;
        private static string? _activeAdaptiveKey;
        private static int _adaptivePid;
        private static int? _adaptiveLimit;
        private static long _lastAdaptiveSample;
        private static bool _adaptiveTelemetryEnabled;

        internal static bool AdaptiveSupported => Supported && ScarlettControl && FpsService.Ready &&
            AllyModel.Current?.BoardPrefix is "RC73X" or AllyModel.XboxAllyX20Board;

        internal static AdaptivePowerProfile? AdaptiveProfile(Game game, PowerSource source) =>
            SettingsStore.Data.AdaptivePowerProfiles.TryGetValue(ManualKey(game, source), out var profile) ? profile : null;

        internal static void SetAdaptiveProfile(Game game, PowerSource source, AdaptivePowerProfile? profile)
        {
            var settings = SettingsStore.Data.AdaptivePowerProfiles;
            var key = ManualKey(game, source);
            if (profile == null) settings.Remove(key);
            else settings[key] = profile;
            SettingsStore.Save();
            Reapply();
        }

        private static int? AdaptiveTarget(PowerSource source)
        {
            var game = ForegroundGame;
            if (!AdaptiveSupported || game == null || EnhancedSleepService.Quiet ||
                AdaptiveProfile(game, source) is not { } profile || Array.IndexOf(AdaptiveFrameTargets, profile.TargetFps) < 0)
            {
                ResetAdaptivePower();
                return null;
            }

            int pid = GameSession.ForegroundProcessId;
            if (!Running.TryGetValue(pid, out var foreground) || !foreground.Games.Any(candidate => candidate.Key == game.Key))
            {
                ResetAdaptivePower();
                return null;
            }

            string key = ManualKey(game, source);
            if (_activeAdaptiveKey != key || _activeAdaptiveProfile != profile || _adaptivePid != pid)
            {
                ResetAdaptivePower();
                _activeAdaptiveKey = key;
                _activeAdaptiveProfile = profile;
                _adaptivePid = pid;
                _adaptiveTelemetryEnabled = true;
            }

            long now = Environment.TickCount64;
            if (_lastAdaptiveSample != 0 && now - _lastAdaptiveSample < 6000) return _adaptiveLimit;
            _lastAdaptiveSample = now;
            FpsService.EnsureForAdaptivePower(true);

            int? temperature = CommandCenterBridge.Metrics.CpuTemperature();
            var frames = FpsService.RecentAppFrames(pid);
            if (temperature is not int degrees || degrees is < 20 or > 110 || (frames == null && degrees < 85))
            {
                AdaptivePolicy.Reset();
                _adaptiveLimit = null;
                return null;
            }

            int minimum = Math.Clamp(profile.MinimumWatts, MinWatts, MaxWatts);
            int maximum = Math.Clamp(profile.MaximumWatts, minimum, MaxWatts);
            int fallback = EffectiveWatts(game, source);
            int start = Math.Clamp(fallback > 0 ? fallback : minimum, minimum, maximum);
            _adaptiveLimit = AdaptivePolicy.Evaluate(_adaptiveLimit ?? start, minimum, maximum, profile.TargetFps,
                frames?.MeanMs ?? 0, frames?.SlowMs ?? 0, degrees);
            return _adaptiveLimit;
        }

        private static void ResetAdaptivePower()
        {
            if (_adaptiveTelemetryEnabled) FpsService.EnsureForAdaptivePower(false);
            _adaptiveTelemetryEnabled = false;
            _activeAdaptiveKey = null;
            _activeAdaptiveProfile = null;
            _adaptivePid = 0;
            _adaptiveLimit = null;
            _lastAdaptiveSample = 0;
            AdaptivePolicy.Reset();
        }
    }
}
