using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Linq;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Scarlett.Pages
{
    public sealed partial class ShellPage
    {
        private PadRow[] AppearanceRows()
        {
            var d = SettingsStore.Data;
            var options = ThemePalette.BuiltIns.Select(x => (x.Id, x.Name)).Append((Id: "custom", Name: "Custom")).ToArray();
            return new PadRow[]
            {
                new() { Label = "Colourway", Glyph = "\uE790", Detail = "Select the row, then use left or right to preview and apply a colourway.",
                    Value = () => options.FirstOrDefault(x => x.Id == d.Colourway).Name ?? options[0].Name,
                    Preview = () => ThemeSample(Appearance.Palette ?? ThemePalette.Original),
                    Adjust = dir =>
                    {
                        int i = Math.Max(0, Array.FindIndex(options, x => x.Id == d.Colourway));
                        SelectAppearance(options[(i + (dir < 0 ? options.Length - 1 : 1)) % options.Length].Id);
                    } },
                new() { Label = "Library card size", Glyph = "\uECAA",
                    Value = () => d.LibraryCardSize switch { -1 => "Compact", 1 => "Large", _ => "Original" },
                    Adjust = dir =>
                    {
                        d.LibraryCardSize = Math.Clamp(Math.Clamp(d.LibraryCardSize, -1, 1) + dir, -1, 1);
                        ApplyLibraryCardSize();
                        SettingsStore.Save();
                    } },
                new() { Label = "Edit custom colours", Glyph = "\uE70F", Invoke = EditAppearance },
                new() { Label = "Import theme JSON", Glyph = "\uE8E5", Invoke = ImportAppearance },
                new() { Label = "Export theme JSON", Glyph = "\uE74E", Invoke = ExportAppearance },
                new() { Label = "Import appearance profile", Detail = "Import palette, library card size and sound preferences. Layout changes are deliberately excluded.", Invoke = ImportAppearanceProfile },
                new() { Label = "Export appearance profile", Invoke = ExportAppearanceProfile },
                new() { Label = "Reset appearance", Glyph = "\uE777", Invoke = () => Confirm(PanelSide.Full,
                    "Restore Original Scarlett, reset the library card size and remove the saved custom palette?", "Reset appearance", () =>
                    {
                        d.CustomThemeJson = null;
                        d.LibraryCardSize = 0;
                        ApplyLibraryCardSize();
                        SelectAppearance("original");
                    }) },
            };
        }

        private void SelectAppearance(string id)
        {
            var d = SettingsStore.Data;
            if (id == "custom" && ThemePalette.Parse(d.CustomThemeJson) == null)
                d.CustomThemeJson = (Appearance.Palette ?? ThemePalette.Original).ToJson();
            d.Colourway = id;
            Appearance.Apply(id, d.CustomThemeJson);
            SettingsStore.Save();
            ActiveSettings?.Refresh();
        }

        private void EditAppearance()
        {
            var draft = ThemePalette.Parse(SettingsStore.Data.CustomThemeJson) ?? Appearance.Palette ?? ThemePalette.Original;
            var panel = new PadPanel(PanelSide.Full, "", "Custom colours", settingsRows: true);
            var roles = Enum.GetValues<ThemeRole>();
            panel.List.SetRows(roles.Select(role => new PadRow
            {
                Label = role == ThemeRole.Focus ? "Controller highlight" : role.ToString(),
                Detail = "Select to cycle preset colours. For a precise value, select the hex editor below.",
                Value = () => ThemePalette.Hex(draft.Get(role)),
                Preview = () => ThemeSample(draft),
                Adjust = dir =>
                {
                    var values = ThemePalette.BuiltIns.Select(x => x.Palette.Get(role)).Distinct().ToArray();
                    int i = Array.IndexOf(values, draft.Get(role));
                    for (int step = 1; step <= values.Length; step++)
                    {
                        uint next = values[(i + (dir < 0 ? -step : step) + values.Length * 2) % values.Length];
                        if (!draft.With(role, next).IsReadable) continue;
                        Apply(role, next);
                        return;
                    }
                    ShowToast("Choose a different text or highlight colour for more contrast.");
                },
            }).Append(new PadRow
            {
                Label = "Edit exact hex colours", Glyph = "\uE70F", Invoke = () =>
                {
                    var editor = new PadPanel(PanelSide.Full, "", "Hex colours", settingsRows: true);
                    editor.List.SetRows(roles.Select(role => new PadRow
                    {
                        Label = role.ToString(),
                        Value = () => ThemePalette.Hex(draft.Get(role)),
                        Invoke = () => EditText(role.ToString(), "#RRGGBB", ThemePalette.Hex(draft.Get(role)), value =>
                        {
                            ThemePalette.TryColor(value, out uint colour);
                            Apply(role, colour);
                        }, value =>
                        {
                            if (ThemePalette.TryColor(value, out uint colour) && draft.With(role, colour).IsReadable) return true;
                            ShowToast("Use #RRGGBB with readable text and a visible selection outline.");
                            return false;
                        }),
                    }));
                    PushSettingsPage(editor, "Hex colours");
                },
            }));
            PushSettingsPage(panel, "Custom colours");

            void Apply(ThemeRole role, uint colour)
            {
                draft = draft.With(role, colour);
                SettingsStore.Data.CustomThemeJson = draft.ToJson();
                SelectAppearance("custom");
                panel.List.RefreshValues();
            }
        }

        private static UIElement ThemeSample(ThemePalette palette)
        {
            SolidColorBrush Paint(uint rgb) => new(Appearance.Rgb(rgb));
            var card = new StackPanel { Spacing = 12, Padding = new Thickness(18), Background = Paint(palette.Card) };
            card.Children.Add(new TextBlock { Text = "Library", FontSize = 22, Foreground = Paint(palette.Text) });
            card.Children.Add(new TextBlock { Text = "Ready to play", Foreground = Paint(palette.ReadableAccent) });
            card.Children.Add(new Border { Padding = new Thickness(12, 6, 12, 6), Background = Paint(palette.Button),
                BorderBrush = Paint(palette.Focus), BorderThickness = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock { Text = "A  Play", Foreground = Paint(palette.ButtonText) } });
            return new Border { Padding = new Thickness(22), Background = Paint(palette.Background),
                Child = new Border { Padding = new Thickness(14), Background = Paint(palette.Panel), Child = card } };
        }

        private async void ImportAppearance()
        {
            try
            {
                var picker = new FileOpenPicker();
                picker.FileTypeFilter.Add(".json");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;
                if ((await file.GetBasicPropertiesAsync()).Size > 16384 ||
                    ThemePalette.Parse(await FileIO.ReadTextAsync(file)) is not { } palette)
                {
                    ShowToast("Invalid theme JSON or insufficient text and selection contrast.");
                    return;
                }
                SettingsStore.Data.CustomThemeJson = palette.ToJson();
                SelectAppearance("custom");
            }
            catch (Exception ex) { DebugLogger.Log($"[Appearance] import failed: {ex.Message}"); ShowToast("Could not import the theme."); }
        }

        private async void ExportAppearance()
        {
            try
            {
                var picker = new FileSavePicker { SuggestedFileName = "scarlett-theme" };
                picker.FileTypeChoices.Add("JSON theme", new[] { ".json" });
                WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                var file = await picker.PickSaveFileAsync();
                if (file != null) await FileIO.WriteTextAsync(file, (Appearance.Palette ?? ThemePalette.Original).ToJson());
            }
            catch (Exception ex) { DebugLogger.Log($"[Appearance] export failed: {ex.Message}"); ShowToast("Could not export the theme."); }
        }
    }
}
