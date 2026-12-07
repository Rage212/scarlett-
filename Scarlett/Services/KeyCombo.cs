using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// A keyboard key a controller button sends, with the modifiers held alongside it, packed into the int the controller
    /// maps store. The low 8 bits are the virtual-key code and the modifier flags sit above them, so values saved before
    /// combinations existed (a plain virtual-key code) still mean that one key, and 0 still means "unmapped".
    /// </summary>
    internal static class KeyCombo
    {
        public const int Ctrl = 0x100, Shift = 0x200, Alt = 0x400, Win = 0x800;
        private const int AllModifiers = Ctrl | Shift | Alt | Win;

        /// <summary>The modifiers in the order they're pressed and named, with the key each one presses.</summary>
        private static readonly (int Flag, ushort Vk, string Name)[] Modifiers =
        {
            (Ctrl, 0xA2, "Ctrl"), (Shift, 0xA0, "Shift"), (Alt, 0xA4, "Alt"), (Win, 0x5B, "Win"),
        };

        /// <summary>
        /// A key with modifiers. A modifier flag that repeats the key itself (Ctrl held with Ctrl) is dropped, so a
        /// modifier key on its own stays a single key.
        /// </summary>
        public static int Pack(int vk, int modifiers)
        {
            vk &= 0xFF;
            modifiers &= AllModifiers;
            if (FlagOf(vk) is int own) modifiers &= ~own;
            return vk == 0 ? 0 : vk | modifiers;
        }

        public static int Pack(int vk, bool ctrl = false, bool shift = false, bool alt = false, bool win = false) =>
            Pack(vk, (ctrl ? Ctrl : 0) | (shift ? Shift : 0) | (alt ? Alt : 0) | (win ? Win : 0));

        /// <summary>The virtual-key code of the key itself.</summary>
        public static int Key(int value) => value > 0 ? value & 0xFF : 0;

        /// <summary>The modifier flags held with the key.</summary>
        public static int ModifiersOf(int value) => value > 0 ? value & AllModifiers : 0;

        public static bool HasCtrl(int value) => (ModifiersOf(value) & Ctrl) != 0;
        public static bool HasShift(int value) => (ModifiersOf(value) & Shift) != 0;
        public static bool HasAlt(int value) => (ModifiersOf(value) & Alt) != 0;
        public static bool HasWin(int value) => (ModifiersOf(value) & Win) != 0;

        /// <summary>A key held with at least one modifier (not a single key, and not unmapped).</summary>
        public static bool IsCombo(int value) => Key(value) != 0 && ModifiersOf(value) != 0;

        /// <summary>The modifier flag a key is (left and right Ctrl are both Ctrl), or null for any other key.</summary>
        public static int? FlagOf(int vk) => vk switch
        {
            0x11 or 0xA2 or 0xA3 => Ctrl,
            0x10 or 0xA0 or 0xA1 => Shift,
            0x12 or 0xA4 or 0xA5 => Alt,
            0x5B or 0x5C => Win,
            _ => null,
        };

        /// <summary>The keys to press, in order: the modifiers, then the key. Release them in reverse.</summary>
        public static IReadOnlyList<ushort> Keys(int value)
        {
            int key = Key(value);
            if (key == 0) return Array.Empty<ushort>();
            var keys = Modifiers.Where(m => (ModifiersOf(value) & m.Flag) != 0).Select(m => m.Vk).ToList();
            keys.Add((ushort)key);
            return keys;
        }

        /// <summary>
        /// "Ctrl", "Shift"… for the modifier flags in a value (or in bare flags), in pressing order. modifierName, when
        /// given, names each flag (for translated names); otherwise the English cap names are used.
        /// </summary>
        public static IEnumerable<string> ModifierNames(int modifiers, Func<int, string>? modifierName = null) =>
            Modifiers.Where(m => (modifiers & AllModifiers & m.Flag) != 0).Select(m => modifierName?.Invoke(m.Flag) ?? m.Name);

        /// <summary>
        /// "H", "Ctrl + Shift + H"; keyName names the key itself (null: shown by unknownKey, by default as its code);
        /// modifierName names the modifier flags (see <see cref="ModifierNames"/>).
        /// </summary>
        public static string Name(int value, Func<int, string?> keyName, Func<int, string>? unknownKey = null,
            Func<int, string>? modifierName = null)
        {
            int key = Key(value);
            string name = keyName(key) ?? unknownKey?.Invoke(key) ?? $"Key 0x{key:X2}";
            return string.Join(" + ", ModifierNames(ModifiersOf(value), modifierName).Append(name));
        }
    }
}
