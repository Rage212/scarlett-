using Microsoft.UI.Dispatching;
using Microsoft.Win32.SafeHandles;
using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Windows.System.Power;

namespace Scarlett.Services.Downloads
{
    /// <summary>Keep supported Scarlett downloads running during a bounded display-off session.</summary>
    internal sealed class DownloadSleepMode : IDisposable
    {
        private static volatile DownloadSleepMode? _current;
        private readonly DispatcherQueue _dispatcher;
        private readonly DispatcherQueueTimer _guard;
        private readonly DownloadJob[] _jobs;
        private readonly SafeFileHandle _request;
        private readonly bool _requireCharger, _shutdown;
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private bool _displayOff;
        private bool _disposed;

        [StructLayout(LayoutKind.Sequential)]
        private struct ReasonContext
        {
            public uint Version, Flags;
            public ReasonData Reason;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct ReasonData
        {
            [FieldOffset(0)] public IntPtr Simple;
            [FieldOffset(0)] public DetailedReason Detailed;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DetailedReason
        {
            public IntPtr Module;
            public uint Id, Count;
            public IntPtr Substitutions;
        }

        private const int SystemRequired = 1, ExecutionRequired = 3;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeFileHandle PowerCreateRequest(ref ReasonContext reason);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PowerSetRequest(SafeFileHandle handle, int type);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PowerClearRequest(SafeFileHandle handle, int type);

        internal static bool Active => _current != null;

        private DownloadSleepMode(DispatcherQueue dispatcher, DownloadJob[] jobs, SafeFileHandle request,
            bool requireCharger, bool shutdown)
        {
            _dispatcher = dispatcher;
            _jobs = jobs;
            _request = request;
            _requireCharger = requireCharger;
            _shutdown = shutdown;
            _guard = dispatcher.CreateTimer();
            _guard.Interval = TimeSpan.FromSeconds(10);
            _guard.Tick += (_, _) => Check(guardTick: true);
            DownloadManager.Changed += OnDownloadChanged;
            _guard.Start();
        }

        internal static string? Start(DispatcherQueue dispatcher, bool requireCharger, bool shutdown)
        {
            if (Active) return "A display-off download session is already running.";
            var jobs = DownloadManager.ActiveJobs.ToArray();
            if (jobs.Length == 0 ||
                jobs.Any(job => job.Source is not (GameSource.Steam or GameSource.Xbox) ||
                    !DownloadSleepPolicy.CanMonitor(job.State)))
                return "Start or resume a Scarlett-managed Steam or Xbox download first.";
            if (PowerService.ForegroundGame != null) return "Close your running game before turning the display off.";
            if (!SafePower(requireCharger)) return "Connect the charger, or check that the battery is above 25%.";
            if (TooWarm()) return "Let the device cool before starting a display-off download.";

            var context = new ReasonContext
            {
                Flags = 1,
                Reason = new ReasonData { Simple = Marshal.StringToHGlobalUni("Scarlett display-off download") },
            };
            SafeFileHandle request;
            try { request = PowerCreateRequest(ref context); }
            finally { Marshal.FreeHGlobal(context.Reason.Simple); }

            if (request.IsInvalid || !PowerSetRequest(request, SystemRequired) || !PowerSetRequest(request, ExecutionRequired))
            {
                request.Dispose();
                DebugLogger.Log("[Downloads] Windows power request unavailable");
                return "Windows declined the keep-awake request.";
            }

            try
            {
                var current = new DownloadSleepMode(dispatcher, jobs, request, requireCharger, shutdown);
                _current = current;
                if (PowerActions.RequestDisplayOff())
                {
                    DebugLogger.Log($"[Downloads] display-off session started with {jobs.Length} jobs");
                    return null;
                }
                current.Stop("Windows rejected display-off");
                return "Windows could not turn off the display.";
            }
            catch
            {
                _current?.Dispose();
                request.Dispose();
                throw;
            }
        }

        internal static void DisplayChanged(bool on)
        {
            var current = _current;
            if (current == null) return;
            current._dispatcher.TryEnqueue(() =>
            {
                if (_current != current) return;
                if (!on) { current._displayOff = true; current.Check(); }
                else if (current._displayOff) current.Stop("display turned back on");
            });
        }

        internal static void Cancel() => _current?.Stop("cancelled");

        private void OnDownloadChanged() => Check();

        private void Check(bool guardTick = false)
        {
            if (_disposed) return;
            if (_elapsed.Elapsed >= TimeSpan.FromHours(1) || (guardTick && !_displayOff) ||
                _jobs.Any(job => !DownloadSleepPolicy.CanMonitor(job.State)) ||
                DownloadManager.ActiveJobs.Any(job => !_jobs.Contains(job)) ||
                (guardTick && (!SafePower(_requireCharger) || TooWarm() || PowerService.ForegroundGame != null)))
            {
                Stop("guard or download queue changed");
                return;
            }
            if (!_jobs.All(job => job.State == DownloadState.Done)) return;

            Stop("all tracked downloads completed");
            if (_shutdown && _displayOff && SafePower(_requireCharger) && PowerService.ForegroundGame == null)
            {
                try { PowerActions.ShutDown(); }
                catch (Exception ex) { DebugLogger.Log($"[Downloads] shutdown failed: {ex.Message}"); }
            }
            // With the display off, releasing our requests lets Windows enter its normal sleep policy.
        }

        private static bool SafePower(bool requireCharger)
        {
            try
            {
                return PowerManager.PowerSupplyStatus == PowerSupplyStatus.Adequate ||
                    (!requireCharger && PowerManager.RemainingChargePercent > 25);
            }
            catch { return false; }
        }

        private static bool TooWarm() => CommandCenterBridge.Metrics.CpuTemperature() is >= 85;

        private void Stop(string reason)
        {
            DebugLogger.Log($"[Downloads] display-off session ended: {reason}");
            Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_current == this) _current = null;
            DownloadManager.Changed -= OnDownloadChanged;
            _guard.Stop();
            PowerClearRequest(_request, ExecutionRequired);
            PowerClearRequest(_request, SystemRequired);
            _request.Dispose();
        }
    }
}
