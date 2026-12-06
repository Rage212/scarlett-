using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// AMD driver graphics features through ADLX (amdadlx64.dll, installed with the Radeon driver):
    /// Radeon Super Resolution (the driver's FSR 1 upscaler, shown as "FSR"), AMD Fluid Motion Frames
    /// (driver frame generation) and Radeon Image Sharpening. Calls go straight through the ADLX C vtables
    /// (layout from the ADLX SDK headers). Everything is optional: on other GPUs, or older drivers, the
    /// features report as unsupported.
    /// </summary>
    public static unsafe class AmdGraphics
    {
        public sealed record Feature(bool Supported, bool On, int Sharpness = 0, int Min = 0, int Max = 0);
        public sealed record Snapshot(Feature Fsr, Feature FrameGen, Feature Sharpening);

        public sealed record FrameLimit(bool Supported, bool Enabled, int Fps = 0, int Min = 0, int Max = 0, int Step = 1);
        private static readonly FrameLimit NoFrameLimit = new(false, false);
        private static FrameLimit? _frameLimitCached;
        private static DateTime _frameLimitCachedAt;

        private static readonly Feature None = new(false, false);
        private static readonly object Gate = new();
        private static IntPtr _system;
        private static bool _tried;
        private static Snapshot? _cached;
        private static DateTime _cachedAt;

        [StructLayout(LayoutKind.Sequential)] private struct IntRange { public int Min, Max, Step; }

        // ADLX_SUCCEEDED: OK, ALREADY_ENABLED, ALREADY_INITIALIZED
        private static bool Ok(int r) => r is 0 or 1 or 2;
        private static void** Vtbl(IntPtr obj) => *(void***)obj;
        private static void Release(IntPtr obj) { if (obj != IntPtr.Zero) ((delegate* unmanaged<IntPtr, int>)Vtbl(obj)[1])(obj); }

        /// <summary>Current state, at most 5 seconds old (the widget asks every second).</summary>
        public static Snapshot Read()
        {
            lock (Gate)
            {
                if (_cached != null && DateTime.UtcNow - _cachedAt < TimeSpan.FromSeconds(5)) return _cached;
                _cached = new Snapshot(Fsr(null, null), FrameGen(null), Sharpening(null, null));
                _cachedAt = DateTime.UtcNow;
                return _cached;
            }
        }

        public static string? SetFsr(bool? on, int? sharpness) => Change(() => Fsr(on, sharpness), "FSR");
        public static string? SetFrameGen(bool on) => Change(() => FrameGen(on), "frame generation");
        public static string? SetSharpening(bool? on, int? sharpness) => Change(() => Sharpening(on, sharpness), "image sharpening");

        private static string? Change(Func<Feature> apply, string name)
        {
            lock (Gate)
            {
                var f = apply();
                _cached = null;
                return f.Supported ? null : $"This device's graphics driver doesn't support {name}";
            }
        }

        // ── ADLX ────────────────────────────────────────────────────────

        private static bool Init()
        {
            if (_system != IntPtr.Zero) return true;
            if (_tried) return false;
            _tried = true;
            try
            {
                if (!NativeLibrary.TryLoad("amdadlx64.dll", typeof(AmdGraphics).Assembly, DllImportSearchPath.System32, out var module))
                {
                    DebugLogger.Log("[AMD] ADLX not installed");
                    return false;
                }
                var query = (delegate* unmanaged<ulong*, int>)NativeLibrary.GetExport(module, "ADLXQueryFullVersion");
                var init = (delegate* unmanaged<ulong, IntPtr*, int>)NativeLibrary.GetExport(module, "ADLXInitialize");
                ulong version;
                int r = query(&version);
                if (!Ok(r)) { DebugLogger.Log($"[AMD] ADLX version query failed ({r})"); return false; }
                IntPtr system;
                r = init(version, &system); // the driver's own version, so older drivers accept it
                if (!Ok(r) || system == IntPtr.Zero) { DebugLogger.Log($"[AMD] ADLX init failed ({r})"); return false; }
                _system = system;
                DebugLogger.Log($"[AMD] ADLX {version >> 48}.{(version >> 32) & 0xFFFF}.{(version >> 16) & 0xFFFF} ready");
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[AMD] ADLX unavailable: {ex.Message}");
                return false;
            }
        }

        /// <summary>IADLXSystem::Get3DSettingsServices (vtable slot 7). Release the result.</summary>
        private static IntPtr Services()
        {
            if (!Init()) return IntPtr.Zero;
            IntPtr svc;
            return Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(_system)[7])(_system, &svc)) ? svc : IntPtr.Zero;
        }

        /// <summary>Radeon Super Resolution: services slot 14; IsSupported 3, IsEnabled 4, SetEnabled 5, range 6, get 7, set 8.</summary>
        private static Feature Fsr(bool? on, int? sharpness)
        {
            IntPtr svc = Services(), rsr = IntPtr.Zero;
            try
            {
                if (svc == IntPtr.Zero || !Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(svc)[14])(svc, &rsr)) || rsr == IntPtr.Zero) return None;
                var v = Vtbl(rsr);
                byte supported = 0, enabled = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[3])(rsr, &supported);
                if (supported == 0) return None;
                if (on is bool o) Log("FSR", ((delegate* unmanaged<IntPtr, byte, int>)v[5])(rsr, (byte)(o ? 1 : 0)));
                IntRange range;
                ((delegate* unmanaged<IntPtr, IntRange*, int>)v[6])(rsr, &range);
                if (sharpness is int s) Log("FSR sharpness", ((delegate* unmanaged<IntPtr, int, int>)v[8])(rsr, Math.Clamp(s, range.Min, range.Max)));
                int sharp = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[4])(rsr, &enabled);
                ((delegate* unmanaged<IntPtr, int*, int>)v[7])(rsr, &sharp);
                return new Feature(true, enabled != 0, sharp, range.Min, range.Max);
            }
            catch (Exception ex) { DebugLogger.Log($"[AMD] FSR: {ex.Message}"); return None; }
            finally { Release(rsr); Release(svc); }
        }

        /// <summary>Fluid Motion Frames: IADLX3DSettingsServices1 slot 17; IsSupported 3, IsEnabled 4, SetEnabled 5.</summary>
        private static Feature FrameGen(bool? on)
        {
            IntPtr svc = Services(), svc1 = IntPtr.Zero, afmf = IntPtr.Zero;
            try
            {
                if (svc == IntPtr.Zero) return None;
                fixed (char* iid = "IADLX3DSettingsServices1")
                    if (!Ok(((delegate* unmanaged<IntPtr, char*, IntPtr*, int>)Vtbl(svc)[2])(svc, iid, &svc1)) || svc1 == IntPtr.Zero) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(svc1)[17])(svc1, &afmf)) || afmf == IntPtr.Zero) return None;
                var v = Vtbl(afmf);
                byte supported = 0, enabled = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[3])(afmf, &supported);
                if (supported == 0) return None;
                if (on is bool o) Log("frame generation", ((delegate* unmanaged<IntPtr, byte, int>)v[5])(afmf, (byte)(o ? 1 : 0)));
                ((delegate* unmanaged<IntPtr, byte*, int>)v[4])(afmf, &enabled);
                return new Feature(true, enabled != 0);
            }
            catch (Exception ex) { DebugLogger.Log($"[AMD] frame generation: {ex.Message}"); return None; }
            finally { Release(afmf); Release(svc1); Release(svc); }
        }

        /// <summary>
        /// Radeon Image Sharpening on the first GPU: IADLXSystem::GetGPUs (1), list Size (3) / At_GPUList (11),
        /// services GetImageSharpening (6); IsSupported 3, IsEnabled 4, range 5, get 6, SetEnabled 7, set 8.
        /// </summary>
        private static Feature Sharpening(bool? on, int? sharpness)
        {
            IntPtr svc = Services(), list = IntPtr.Zero, gpu = IntPtr.Zero, ris = IntPtr.Zero;
            try
            {
                if (svc == IntPtr.Zero) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(_system)[1])(_system, &list)) || list == IntPtr.Zero) return None;
                if (((delegate* unmanaged<IntPtr, uint>)Vtbl(list)[3])(list) == 0) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Vtbl(list)[11])(list, 0, &gpu)) || gpu == IntPtr.Zero) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Vtbl(svc)[6])(svc, gpu, &ris)) || ris == IntPtr.Zero) return None;
                var v = Vtbl(ris);
                byte supported = 0, enabled = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[3])(ris, &supported);
                if (supported == 0) return None;
                if (on is bool o) Log("image sharpening", ((delegate* unmanaged<IntPtr, byte, int>)v[7])(ris, (byte)(o ? 1 : 0)));
                IntRange range;
                ((delegate* unmanaged<IntPtr, IntRange*, int>)v[5])(ris, &range);
                if (sharpness is int s) Log("sharpening amount", ((delegate* unmanaged<IntPtr, int, int>)v[8])(ris, Math.Clamp(s, range.Min, range.Max)));
                int sharp = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[4])(ris, &enabled);
                ((delegate* unmanaged<IntPtr, int*, int>)v[6])(ris, &sharp);
                return new Feature(true, enabled != 0, sharp, range.Min, range.Max);
            }
            catch (Exception ex) { DebugLogger.Log($"[AMD] image sharpening: {ex.Message}"); return None; }
            finally { Release(ris); Release(gpu); Release(list); Release(svc); }
        }

        // Global driver frame-rate target, separate from Auto TDP's measured FPS target.
        // ADLX SDK I3DSettings.h: GetFrameRateTargetControl slot 9;
        // IsSupported 3, IsEnabled 4, GetFPSRange 5, GetFPS 6, SetEnabled 7, SetFPS 8.
        public static FrameLimit ReadFrameLimit()
        {
            lock (Gate)
            {
                if (_frameLimitCached != null && DateTime.UtcNow - _frameLimitCachedAt < TimeSpan.FromSeconds(5))
                    return _frameLimitCached;
                _frameLimitCached = AccessFrameLimit(null, null, out _);
                _frameLimitCachedAt = DateTime.UtcNow;
                return _frameLimitCached;
            }
        }

        public static string? SetFrameLimit(bool? enabled, int? fps)
        {
            lock (Gate)
            {
                var state = AccessFrameLimit(enabled, fps, out var error);
                _frameLimitCached = null;
                return error ?? (!state.Supported ? "AMD frame-rate target control is unavailable on this driver." : null);
            }
        }

        private static FrameLimit AccessFrameLimit(bool? enable, int? fps, out string? error)
        {
            error = null;
            IntPtr svc = IntPtr.Zero, list = IntPtr.Zero, gpu = IntPtr.Zero, target = IntPtr.Zero;
            try
            {
                svc = Services();
                if (svc == IntPtr.Zero) return NoFrameLimit;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(_system)[1])(_system, &list)) || list == IntPtr.Zero) return NoFrameLimit;
                // Do not silently choose a GPU on a multi-GPU system.
                if (((delegate* unmanaged<IntPtr, uint>)Vtbl(list)[3])(list) != 1) return NoFrameLimit;
                if (!Ok(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Vtbl(list)[11])(list, 0, &gpu)) || gpu == IntPtr.Zero) return NoFrameLimit;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Vtbl(svc)[9])(svc, gpu, &target)) || target == IntPtr.Zero) return NoFrameLimit;
                var v = Vtbl(target);
                byte supported = 0, enabled = 0;
                IntRange range = default;
                int current = 0;
                if (!Ok(((delegate* unmanaged<IntPtr, byte*, int>)v[3])(target, &supported)) || supported == 0 ||
                    !Ok(((delegate* unmanaged<IntPtr, byte*, int>)v[4])(target, &enabled)) ||
                    !Ok(((delegate* unmanaged<IntPtr, IntRange*, int>)v[5])(target, &range)) ||
                    range.Min <= 0 || range.Max < range.Min || range.Max > 1000 || range.Step <= 0 ||
                    !Ok(((delegate* unmanaged<IntPtr, int*, int>)v[6])(target, &current)))
                    return NoFrameLimit;

                if (fps is int desired)
                {
                    int clamped = Math.Clamp(desired, range.Min, range.Max);
                    int value = range.Min + (clamped - range.Min) / range.Step * range.Step;
                    int result = ((delegate* unmanaged<IntPtr, int, int>)v[8])(target, value);
                    Log("frame-rate limit", result);
                    if (!Ok(result)) error = "The graphics driver rejected the requested FPS limit.";
                    else if (!Ok(((delegate* unmanaged<IntPtr, int*, int>)v[6])(target, &current)) || current != value)
                        error = "The requested FPS limit could not be verified.";
                }
                if (enable is bool on && error == null)
                {
                    int result = ((delegate* unmanaged<IntPtr, byte, int>)v[7])(target, (byte)(on ? 1 : 0));
                    Log("frame-rate limit toggle", result);
                    if (!Ok(result)) error = "The graphics driver rejected the frame-rate limiter change.";
                    else if (!Ok(((delegate* unmanaged<IntPtr, byte*, int>)v[4])(target, &enabled)) || (enabled != 0) != on)
                        error = "The frame-rate limiter state could not be verified.";
                }
                return new FrameLimit(true, enabled != 0, current, range.Min, range.Max, range.Step);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[AMD] frame-rate target: {ex.Message}");
                error = "AMD frame-rate target control could not be accessed.";
                return NoFrameLimit;
            }
            finally { Release(target); Release(gpu); Release(list); Release(svc); }
        }

        private static void Log(string what, int result) =>
            DebugLogger.Log(Ok(result) ? $"[AMD] {what} set" : $"[AMD] setting {what} failed ({result})");
    }
}
