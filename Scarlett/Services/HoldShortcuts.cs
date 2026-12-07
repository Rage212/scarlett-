using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// What holding one of the Ally's extra buttons does. Two slots: Library (the Library button on the Xbox Allys, the
    /// Armoury Crate button on the Ally / Ally X; codes 147 and 56, one button for holds as in
    /// <see cref="AllyButtonGestures"/>) and Command Center (166). Each runs one of <see cref="Actions"/>, by its
    /// CommandCenterBridge.RunAction id, or nothing. Saved as slot → action for the slots that differ from the default;
    /// a slot that isn't saved, or holds a value this version doesn't know, has its default.
    /// The saved map is read on the button listener's thread, so it is never changed in place: <see cref="With"/>
    /// returns a new one.
    /// </summary>
    internal static class HoldShortcuts
    {
        internal const string LibrarySlot = "library", CommandCenterSlot = "commandCenter";
        internal const string Nothing = "none", TaskView = "taskview", GameBar = "gamebar", Screenshot = "screenshot",
            Record = "record", Keyboard = "keyboard", TaskManager = "taskmgr";

        /// <summary>Every choice, in the order the setting steps through them.</summary>
        internal static readonly string[] Actions = { Nothing, TaskView, GameBar, Screenshot, Record, Keyboard, TaskManager };

        /// <summary>The slot a button's hold uses (by press code), or null for a button without one.</summary>
        internal static string? SlotFor(byte code) => code switch
        {
            AllyButtonGestures.ArmouryCratePress or AllyButtonGestures.LibraryPress => LibrarySlot,
            AllyButtonGestures.CommandCenterPress => CommandCenterSlot,
            _ => null,
        };

        internal static string Default(string slot) => slot == CommandCenterSlot ? GameBar : TaskView;

        /// <summary>The slot's action: the saved one when it is known, otherwise the default. May be <see cref="Nothing"/>.</summary>
        internal static string ActionFor(string slot, IReadOnlyDictionary<string, string>? saved) =>
            saved != null && saved.TryGetValue(slot, out var action) && Array.IndexOf(Actions, action) >= 0 ? action : Default(slot);

        /// <summary>The action a hold of this button runs, or null when it has none (another button, or set to nothing).</summary>
        internal static string? ActionForButton(byte code, IReadOnlyDictionary<string, string>? saved) =>
            SlotFor(code) is { } slot && ActionFor(slot, saved) is var action && action != Nothing ? action : null;

        /// <summary>The next or previous choice after the slot's current one, wrapping around.</summary>
        internal static string Step(string slot, IReadOnlyDictionary<string, string>? saved, int dir)
        {
            int i = Array.IndexOf(Actions, ActionFor(slot, saved));
            return Actions[(i + (dir < 0 ? Actions.Length - 1 : 1)) % Actions.Length];
        }

        /// <summary>A new saved map with the slot set to the action; null when every slot is at its default.</summary>
        internal static Dictionary<string, string>? With(IReadOnlyDictionary<string, string>? saved, string slot, string action)
        {
            var next = new Dictionary<string, string>();
            foreach (var s in new[] { LibrarySlot, CommandCenterSlot })
            {
                var a = s == slot ? action : ActionFor(s, saved);
                if (a != Default(s)) next[s] = a;
            }
            return next.Count == 0 ? null : next;
        }
    }
}
