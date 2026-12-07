using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// What a single press of one of the Ally's extra buttons does, in the same two slots as <see cref="HoldShortcuts"/>
    /// (Library: the Library button, or the Armoury Crate button on the Ally / Ally X; Command Center). Each is
    /// <see cref="Default"/>, what Scarlett has always done with the press (the Library opens Scarlett's Library, Command
    /// Center the in-game menu or the widget), or one of the hold actions by its id, or <see cref="HoldShortcuts.Nothing"/>.
    /// Saved as slot → choice for the slots that aren't the default; a slot that isn't saved, or holds a value this version
    /// doesn't know, is the default. Read on the button listener's thread, so never changed in place: <see cref="With"/>
    /// returns a new map.
    /// </summary>
    internal static class PressShortcuts
    {
        internal const string Default = "default";

        /// <summary>Every choice, in the order the setting lists them.</summary>
        internal static readonly string[] Actions =
        {
            Default, HoldShortcuts.Nothing, HoldShortcuts.TaskView, HoldShortcuts.GameBar, HoldShortcuts.Screenshot,
            HoldShortcuts.Record, HoldShortcuts.Keyboard, HoldShortcuts.TaskManager,
        };

        /// <summary>The slot's choice: the saved one when it is known, otherwise <see cref="Default"/>.</summary>
        internal static string ActionFor(string slot, IReadOnlyDictionary<string, string>? saved) =>
            saved != null && saved.TryGetValue(slot, out var action) && Array.IndexOf(Actions, action) >= 0 ? action : Default;

        /// <summary>The choice for a press of this button (by press code): <see cref="Default"/> for a button without a slot.</summary>
        internal static string ActionForButton(byte code, IReadOnlyDictionary<string, string>? saved) =>
            HoldShortcuts.SlotFor(code) is { } slot ? ActionFor(slot, saved) : Default;

        /// <summary>A new saved map with the slot set to the choice; null when every slot is at its default.</summary>
        internal static Dictionary<string, string>? With(IReadOnlyDictionary<string, string>? saved, string slot, string action)
        {
            var next = new Dictionary<string, string>();
            foreach (var s in new[] { HoldShortcuts.LibrarySlot, HoldShortcuts.CommandCenterSlot })
            {
                var a = s == slot ? action : ActionFor(s, saved);
                if (a != Default) next[s] = a;
            }
            return next.Count == 0 ? null : next;
        }
    }
}
