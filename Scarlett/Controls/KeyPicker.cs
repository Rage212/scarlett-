using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.UI;

namespace Scarlett.Controls
{
    /// <summary>
    /// An on-screen keyboard driven by the D-pad, for choosing the key a controller button sends.
    /// LT / RT switch between the keyboard and the extra keys (numpad, navigation, media). Menu on Ctrl, Shift, Alt or
    /// Win holds that modifier with the next key picked, for a combination such as Ctrl + Shift + H.
    /// </summary>
    internal sealed class KeyPicker : Grid
    {
        private sealed record Key(string Cap, string Name, int Vk, double Width);

        private static readonly Key[][] Main = BuildMain();
        private static readonly Key[][] More = BuildMore();
        private const double U = 58, Gap = 6;

        private readonly Canvas _canvas = new();
        private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        private readonly TextBlock _pending = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        private readonly List<(Key Key, Border Cap, int Row)> _caps = new();
        private Key[][] _layout = Main;
        private int _row, _col;
        private readonly Func<int?> _current;
        /// <summary>Modifier flags (<see cref="KeyCombo"/>) held with the next key picked.</summary>
        private int _modifiers;

        /// <summary>The key under the cursor changed.</summary>
        public event Action? Moved;
        /// <summary>A key was chosen: a virtual-key code, with modifier flags when it's a combination (see <see cref="KeyCombo"/>).</summary>
        public event Action<int>? Picked;

        public string FocusedName => _layout[_row][_col].Name;
        public int FocusedVk => _layout[_row][_col].Vk;

        /// <param name="current">The key or combination the button sends now (opens on it, its modifiers held).</param>
        /// <param name="start">Where to open when there is no current key (e.g. the last key picked); otherwise Esc.</param>
        public KeyPicker(Func<int?> current, int? start = null)
        {
            _current = current;
            RowSpacing = 18;
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            head.Children.Add(PadPanel.Glyph("LT"));
            head.Children.Add(_tabs);
            head.Children.Add(PadPanel.Glyph("RT"));
            head.Children.Add(_pending);
            Children.Add(head);
            var box = new Viewbox { Child = _canvas, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left };
            SetRow(box, 1);
            Children.Add(box);
            // A button that already sends a combination opens with its modifiers held and its key under the cursor.
            if (current() is int value) _modifiers = KeyCombo.ModifiersOf(value);
            Show(Main);
            if (current() is int vk) FocusVk(KeyCombo.Key(vk));
            else if (start is int key) FocusVk(KeyCombo.Key(key));
        }

        /// <summary>D-pad moves; A picks; Menu holds a modifier with the next key; LT/RT switch layouts. B is left to the page.</summary>
        public bool Handle(PadButton button)
        {
            switch (button)
            {
                case PadButton.Left: Move(0, -1); return true;
                case PadButton.Right: Move(0, 1); return true;
                case PadButton.Up: Move(-1, 0); return true;
                case PadButton.Down: Move(1, 0); return true;
                case PadButton.LT or PadButton.RT:
                    Show(_layout == Main ? More : Main);
                    UiSound.Play(ElementSoundKind.Focus);
                    Moved?.Invoke();
                    return true;
                case PadButton.A:
                    UiSound.Play(ElementSoundKind.Invoke);
                    // Without held modifiers this is the key on its own, Ctrl or Shift included.
                    Picked?.Invoke(KeyCombo.Pack(FocusedVk, _modifiers));
                    return true;
                case PadButton.Menu:
                    // Taken on every key: an unhandled Menu would close the whole settings panel.
                    if (KeyCombo.FlagOf(FocusedVk) is int flag)
                    {
                        _modifiers ^= flag;
                        UiSound.Play(ElementSoundKind.Invoke);
                        Paint();
                        Moved?.Invoke();
                    }
                    return true;
            }
            return false;
        }

        public void Refresh() => Paint();

        private void FocusVk(int vk)
        {
            foreach (var layout in new[] { Main, More })
                for (int r = 0; r < layout.Length; r++)
                    for (int c = 0; c < layout[r].Length; c++)
                        if (layout[r][c].Vk == vk)
                        {
                            if (layout != _layout) Show(layout);
                            _row = r; _col = c; Paint();
                            return;
                        }
        }

        private void Move(int dr, int dc)
        {
            if (dc != 0)
            {
                int c = _col + dc;
                if (c < 0 || c >= _layout[_row].Length) return;
                _col = c;
            }
            else
            {
                int r = _row + dr;
                if (r < 0 || r >= _layout.Length) return;
                double x = Center(_layout[_row], _col);
                _col = Enumerable.Range(0, _layout[r].Length).OrderBy(i => Math.Abs(Center(_layout[r], i) - x)).First();
                _row = r;
            }
            UiSound.Play(ElementSoundKind.Focus);
            Paint();
            Moved?.Invoke();
        }

        private static double Center(Key[] row, int index) => row.Take(index).Sum(k => k.Width) + row[index].Width / 2;

        private void Show(Key[][] layout)
        {
            _layout = layout;
            _row = Math.Min(_row, layout.Length - 1);
            _col = Math.Min(_col, layout[_row].Length - 1);
            _canvas.Children.Clear();
            _caps.Clear();
            for (int r = 0; r < layout.Length; r++)
            {
                double x = 0;
                foreach (var key in layout[r])
                {
                    var cap = new Border
                    {
                        Width = key.Width * U - Gap, Height = U - Gap, CornerRadius = new CornerRadius(8),
                        Child = new TextBlock
                        {
                            Text = key.Cap, FontSize = key.Cap.Length > 3 ? 14 : 19, FontWeight = FontWeights.SemiBold,
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        },
                    };
                    Canvas.SetLeft(cap, x * U); Canvas.SetTop(cap, r * U);
                    _canvas.Children.Add(cap);
                    _caps.Add((key, cap, r));
                    x += key.Width;
                }
            }
            _canvas.Width = 15 * U; _canvas.Height = layout.Length * U;
            _tabs.Children.Clear();
            foreach (var (label, l) in new[] { (L10n.Get("KeyboardTab"), Main), (L10n.Get("MoreKeys"), More) })
                _tabs.Children.Add(new Border
                {
                    Padding = new Thickness(14, 5, 14, 6), CornerRadius = new CornerRadius(15),
                    Background = new SolidColorBrush(l == layout ? Colors.White : ColorHelper.FromArgb(0x1A, 255, 255, 255)),
                    Child = new TextBlock { Text = label, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(l == layout ? Colors.Black : Colors.White) },
                });
            Paint();
        }

        private void Paint()
        {
            int? current = _current() is int value ? KeyCombo.Key(value) : null;
            var focused = _layout[_row][_col];
            foreach (var (key, cap, _) in _caps)
            {
                bool isFocused = ReferenceEquals(key, focused), isCurrent = key.Vk == current;
                // Held modifiers: both caps of the modifier get a green outline and tint.
                bool held = KeyCombo.FlagOf(key.Vk) is int flag && (_modifiers & flag) != 0;
                cap.Background = new SolidColorBrush(isCurrent ? C(0x84, 0xE0, 0x8C) : held ? C(0x84, 0xE0, 0x8C, 0x40)
                    : isFocused ? C(255, 255, 255, 0x38) : C(255, 255, 255, 0x14));
                cap.BorderBrush = new SolidColorBrush(isFocused ? Colors.White : held ? C(0x84, 0xE0, 0x8C) : Colors.Transparent);
                cap.BorderThickness = new Thickness(isFocused || held ? 3 : 0);
                ((TextBlock)cap.Child).Foreground = new SolidColorBrush(isCurrent ? C(0x0B, 0x1A, 0x0C) : Colors.White);
            }
            _pending.Text = _modifiers == 0 ? "" : string.Join(" + ", KeyCombo.ModifierNames(_modifiers, ControllerMap.ModifierName).Append("…"));
            _pending.Foreground = new SolidColorBrush(C(0x84, 0xE0, 0x8C));
        }

        private static Color C(byte r, byte g, byte b, byte a = 255) => ColorHelper.FromArgb(a, r, g, b);

        // ------------------------------------------------------------------ layouts

        /// <summary>Display name for a virtual-key code, or null if it isn't on either layout.</summary>
        public static string? NameOf(int vk) =>
            Main.Concat(More).SelectMany(r => r).FirstOrDefault(k => k.Vk == vk)?.Name;

        private static Key K(string cap, int vk, double width = 1, string? name = null) => new(cap, name ?? cap, vk, width);

        private static Key[][] BuildMain()
        {
            Key[] Row(string chars, Func<char, int> vk) => chars.Select(c => K(c.ToString(), vk(c))).ToArray();
            var f = Enumerable.Range(1, 12).Select(i => K($"F{i}", 0x6F + i)).ToArray();
            return new[]
            {
                new[] { K("Esc", 0x1B) }.Concat(f).Concat(new[] { K("Ins", 0x2D, name: "Insert"), K("Del", 0x2E, name: "Delete") }).ToArray(),
                new[] { K("`", 0xC0) }.Concat(Row("1234567890", c => c)).Concat(new[] { K("-", 0xBD), K("=", 0xBB), K("Backspace", 0x08, 2) }).ToArray(),
                new[] { K("Tab", 0x09, 1.5) }.Concat(Row("QWERTYUIOP", c => c)).Concat(new[] { K("[", 0xDB), K("]", 0xDD), K("\\", 0xDC, 1.5) }).ToArray(),
                new[] { K("Caps", 0x14, 1.75, "Caps Lock") }.Concat(Row("ASDFGHJKL", c => c)).Concat(new[] { K(";", 0xBA), K("'", 0xDE), K("Enter", 0x0D, 2.25) }).ToArray(),
                new[] { K("Shift", 0xA0, 2.25, "Left Shift") }.Concat(Row("ZXCVBNM", c => c)).Concat(new[] { K(",", 0xBC), K(".", 0xBE), K("/", 0xBF), K("Shift", 0xA1, 2.75, "Right Shift") }).ToArray(),
                new[]
                {
                    K("Ctrl", 0xA2, 1.5, "Left Ctrl"), K("Win", 0x5B, 1.25, "Windows"), K("Alt", 0xA4, 1.25, "Left Alt"), K("Space", 0x20, 4.5),
                    K("Alt", 0xA5, 1.25, "Right Alt"), K("Ctrl", 0xA3, 1.25, "Right Ctrl"),
                    K("←", 0x25, name: "Left arrow"), K("↑", 0x26, name: "Up arrow"), K("↓", 0x28, name: "Down arrow"), K("→", 0x27, name: "Right arrow"),
                },
            };
        }

        private static Key[][] BuildMore() => new[]
        {
            Enumerable.Range(0, 10).Select(i => K($"Num {i}", 0x60 + i, 1.5, $"Numpad {i}")).ToArray(),
            new[]
            {
                K("Num +", 0x6B, 1.5, "Numpad +"), K("Num -", 0x6D, 1.5, "Numpad -"), K("Num *", 0x6A, 1.5, "Numpad *"), K("Num /", 0x6F, 1.5, "Numpad /"),
                K("Num .", 0x6E, 1.5, "Numpad ."), K("Home", 0x24, 1.5), K("End", 0x23, 1.5), K("PgUp", 0x21, 1.5, "Page Up"),
                K("PgDn", 0x22, 1.5, "Page Down"), K("PrtSc", 0x2C, 1.5, "Print Screen"),
            },
            new[]
            {
                K("Vol -", 0xAE, 2.5, "Volume down"), K("Vol +", 0xAF, 2.5, "Volume up"), K("Mute", 0xAD, 2.5),
                K("Play / Pause", 0xB3, 2.5), K("Previous", 0xB1, 2.5, "Previous track"), K("Next", 0xB0, 2.5, "Next track"),
            },
        };
    }
}
