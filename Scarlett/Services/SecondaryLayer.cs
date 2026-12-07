using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// The secondary layer: one or both back paddles set to "Secondary function"; while one is held, the other buttons
    /// perform their secondary function (a key or combination, held as long as the button; or a Windows action, run once
    /// when the button goes down). This is the part that decides what is wanted; GameControllerMapping reads the
    /// controller, presses the keys and runs the actions. It grew out of the unreleased "back button shortcuts" (a back
    /// button held with another button sends keys) and keeps their mechanism: a paddle in the role has the controller
    /// chip type F13 / F14, which is the only sign Scarlett gets that it is held, and the other button is read through
    /// XInput. Kept free of Windows calls so it can be tested.
    /// Known limit: Scarlett sits beside the controller, not between it and the game, so the button's own press still
    /// reaches the game (or app) while the paddle is held; only the button's ordinary keyboard key is replaced.
    /// </summary>
    internal static class SecondaryLayer
    {
        /// <summary>While the layer is held, the button whose controller output shows up in XInput as Mask sends Keys or runs Action.</summary>
        public readonly record struct Chord(GamepadInputId Button, uint Mask, IReadOnlyList<ushort> Keys, string? Action);

        public static bool IsPaddle(GamepadInputId id) => id is GamepadInputId.BackLeft or GamepadInputId.BackRight;

        /// <summary>Whether a value is a usable secondary: a key, or a Windows action this version knows (not "none").</summary>
        public static bool IsSet(SecondaryFunction? f) =>
            f != null && (KeyCombo.Key(f.Key) != 0 || IsKnownAction(f.Action));

        public static bool IsKnownAction(string? action) =>
            action != null && action != HoldShortcuts.Nothing && Array.IndexOf(HoldShortcuts.Actions, action) >= 0;

        /// <summary>Whether at least one paddle is set to Secondary function (the layer is on).</summary>
        public static bool HasPaddle(IReadOnlyCollection<GamepadInputId> paddles) => paddles.Any(IsPaddle);

        /// <summary>Set or clear a paddle's Secondary-function role. Anything but a paddle is ignored.</summary>
        public static void SetPaddle(List<GamepadInputId> paddles, GamepadInputId paddle, bool on)
        {
            if (!IsPaddle(paddle)) return;
            paddles.RemoveAll(p => p == paddle || !IsPaddle(p));
            if (on) paddles.Add(paddle);
            paddles.Sort();
        }

        /// <summary>
        /// Set or (null / nothing in it) remove a button's secondary function. Paddles can't have one, and a value
        /// holding both a key and an action keeps only the key.
        /// </summary>
        public static void Set(Dictionary<GamepadInputId, SecondaryFunction> secondaries, GamepadInputId button, SecondaryFunction? value)
        {
            if (IsPaddle(button) || button == GamepadInputId.Nothing) return;
            if (value != null && KeyCombo.Key(value.Key) != 0)
                secondaries[button] = new SecondaryFunction { Key = value.Key };
            else if (value != null && IsKnownAction(value.Action))
                secondaries[button] = new SecondaryFunction { Action = value.Action };
            else secondaries.Remove(button);
        }

        /// <summary>
        /// The chords to watch for. maskOf gives the XInput bit a button shows up as in the current map (0: it can't be
        /// seen, for example a button set to send nothing there), so those are skipped.
        /// </summary>
        public static List<Chord> Build(IReadOnlyDictionary<GamepadInputId, SecondaryFunction> secondaries, Func<GamepadInputId, uint> maskOf)
        {
            var chords = new List<Chord>();
            foreach (var (button, f) in secondaries)
            {
                if (IsPaddle(button) || !IsSet(f)) continue;
                uint mask = maskOf(button);
                if (mask == 0) continue;
                chords.Add(KeyCombo.Key(f.Key) != 0
                    ? new Chord(button, mask, KeyCombo.Keys(f.Key), null)
                    : new Chord(button, mask, Array.Empty<ushort>(), f.Action));
            }
            return chords;
        }

        /// <summary>
        /// The keys to hold this tick, modifiers first. bindings: XInput mask → a button's ordinary keys. backKeys: a back
        /// button sending a combination by itself → its keys (held while that paddle is down). While the layer is held,
        /// a button with a secondary sends it instead of its ordinary keys; buttons without one keep theirs.
        /// </summary>
        public static List<ushort> Wanted(IReadOnlyDictionary<uint, IReadOnlyList<ushort>> bindings,
            IReadOnlyDictionary<GamepadInputId, IReadOnlyList<ushort>> backKeys, IReadOnlyList<Chord> chords,
            bool layerHeld, IReadOnlySet<GamepadInputId> backsDown, uint pressed)
        {
            var wanted = new List<ushort>();
            uint replaced = 0;
            if (layerHeld)
                foreach (var chord in chords) replaced |= chord.Mask;
            foreach (var (mask, keys) in bindings)
                if ((mask & pressed & ~replaced) != 0) Want(keys);
            foreach (var (back, keys) in backKeys)
                if (backsDown.Contains(back)) Want(keys);
            if (layerHeld)
                foreach (var chord in chords)
                    if (chord.Action == null && (chord.Mask & pressed) != 0) Want(chord.Keys);
            // Modifiers go down before any key, even when two sources start in the same tick.
            return wanted.OrderBy(k => KeyCombo.FlagOf(k) == null).ToList();

            void Want(IReadOnlyList<ushort> keys)
            {
                foreach (var key in keys)
                    if (!wanted.Contains(key)) wanted.Add(key);
            }
        }

        /// <summary>
        /// The Windows actions to run this tick: a chord's action runs once when its button goes down while the layer is
        /// held. fired holds the masks that already ran; a mask leaves it when its button is released, so holding the
        /// button doesn't repeat the action.
        /// </summary>
        public static List<string> ActionsToRun(IReadOnlyList<Chord> chords, bool layerHeld, uint pressed, ref uint fired)
        {
            fired &= pressed;
            var run = new List<string>();
            if (!layerHeld) return run;
            foreach (var chord in chords)
            {
                if (chord.Action == null || (chord.Mask & pressed) == 0 || (chord.Mask & fired) != 0) continue;
                run.Add(chord.Action);
            }
            foreach (var chord in chords)
                if (chord.Action != null && (chord.Mask & pressed) != 0) fired |= chord.Mask;
            return run;
        }

        /// <summary>
        /// Settings written by the unreleased "back button shortcuts" build: every back button that had a shortcut
        /// becomes a Secondary-function paddle, and its "with button → keys" entries become those buttons' secondary
        /// functions. A button with a shortcut on both back buttons keeps the left one's (one shared layer now). A
        /// secondary already set is kept. The caller drops the old entry afterwards. Returns whether there was one.
        /// </summary>
        public static bool Migrate(Dictionary<GamepadInputId, Dictionary<GamepadInputId, int>>? shortcuts,
            List<GamepadInputId> paddles, Dictionary<GamepadInputId, SecondaryFunction> secondaries)
        {
            if (shortcuts == null) return false;
            foreach (var back in new[] { GamepadInputId.BackLeft, GamepadInputId.BackRight })
            {
                if (!shortcuts.TryGetValue(back, out var own) || own == null) continue;
                var usable = own.Where(s => !IsPaddle(s.Key) && s.Key != GamepadInputId.Nothing && KeyCombo.Key(s.Value) != 0).ToList();
                if (usable.Count == 0) continue;
                if (!paddles.Contains(back)) SetPaddle(paddles, back, true);
                foreach (var (other, value) in usable)
                    if (!secondaries.ContainsKey(other))
                        secondaries[other] = new SecondaryFunction { Key = value };
            }
            return true;
        }
    }
}
