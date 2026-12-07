using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Scarlett.Controls
{
    /// <summary>
    /// Motion for sliders: values glide to where they're going (fast enough to keep up with a held button), and
    /// pushing past either end bumps against it, with a small click in the controller.
    /// </summary>
    internal static class SliderMotion
    {
        private sealed class Glide
        {
            public required Action<double> Apply;
            public double Current, Target;
        }

        private static readonly Dictionary<object, Glide> Active = new();
        private static bool _hooked;
        private static TimeSpan _lastFrame;

        // Last value shown for each key, so the next change glides from there.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Box> Shown = new();
        private sealed class Box { public double Value; }

        /// <summary>
        /// Move a value smoothly towards <paramref name="target"/>, calling <paramref name="apply"/> every frame.
        /// The first call for a key shows the target straight away. Each frame closes most of the gap, so quick presses
        /// stay responsive instead of queueing up.
        /// </summary>
        public static void To(object key, double target, Action<double> apply)
        {
            if (Active.TryGetValue(key, out var g)) { g.Target = target; g.Apply = apply; return; }
            if (!Shown.TryGetValue(key, out var box)) { Shown.Add(key, new Box { Value = target }); apply(target); return; }
            if (Math.Abs(box.Value - target) < 0.25) { box.Value = target; apply(target); return; }
            Active[key] = new Glide { Apply = apply, Current = box.Value, Target = target };
            if (!_hooked) { CompositionTarget.Rendering += OnFrame; _hooked = true; _lastFrame = default; }
        }

        private static void OnFrame(object? sender, object e)
        {
            var now = e is RenderingEventArgs r ? r.RenderingTime : TimeSpan.Zero;
            double dt = _lastFrame == default || now <= _lastFrame ? 1 / 60.0 : Math.Min(0.05, (now - _lastFrame).TotalSeconds);
            _lastFrame = now;
            // About 90% of the way in 80 ms: snappy, but you still see it travel.
            double k = 1 - Math.Exp(-dt / 0.035);
            var done = new List<object>();
            foreach (var (key, g) in Active)
            {
                g.Current += (g.Target - g.Current) * k;
                if (Math.Abs(g.Target - g.Current) < 0.25) { g.Current = g.Target; done.Add(key); }
                g.Apply(g.Current);
                if (Shown.TryGetValue(key, out var box)) box.Value = g.Current;
            }
            foreach (var key in done) Active.Remove(key);
            if (Active.Count == 0) { CompositionTarget.Rendering -= OnFrame; _hooked = false; }
        }

        /// <summary>Pushed past an end: the element knocks against it and springs back, with a light click.</summary>
        public static void Bump(UIElement el, int dir)
        {
            el.TranslationTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(90) };
            el.Translation = new Vector3(dir * 7, 0, 0);
            var timer = el.DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(95);
            timer.IsRepeating = false;
            timer.Tick += (_, _) => el.Translation = Vector3.Zero;
            timer.Start();
            UiSound.Play(Microsoft.UI.Xaml.ElementSoundKind.Hide);
            Click(0.45, 45);
        }

        /// <summary>A short rumble in both grips (XInput reaches the controller in the background too).</summary>
        internal static void Click(double strength, int ms)
        {
            var v = new XInputVibration { Left = (ushort)(strength * 0.6 * 65535), Right = (ushort)(strength * 65535) };
            for (uint slot = 0; slot < 4; slot++) XInputSetState(slot, ref v);
            _ = Task.Delay(ms).ContinueWith(_ =>
            {
                var off = new XInputVibration();
                for (uint slot = 0; slot < 4; slot++) XInputSetState(slot, ref off);
            });
        }

        [StructLayout(LayoutKind.Sequential)] private struct XInputVibration { public ushort Left, Right; }
        [DllImport("xinput1_4.dll")] private static extern int XInputSetState(uint slot, ref XInputVibration vibration);
    }
}
