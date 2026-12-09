using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Scarlett.Pages
{
    public sealed partial class ShellPage
    {
        private PadRow[] AppearanceStudioRows() =>
        [
            new() { Label = "Edit appearance", OpensPage = true, Invoke = OpenAppearanceStudio,
                Value = () => (StudioStore.Current.Active ?? StudioProfile.Original).Name },
        ];

        private void OpenAppearanceStudio()
        {
            var saved = StudioStore.Current.Active ?? StudioProfile.Original;
            var draft = saved;
            var undo = new Stack<StudioProfile>();
            var redo = new Stack<StudioProfile>();
            var panel = new PadPanel(PanelSide.Full, "Appearance Studio", "Palette", settingsRows: true);
            bool showOriginal = false, changesOnly = false, advanced = false, closed = false;
            string query = "";
            var preview = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(12) };
            panel.Extra = preview;
            panel.Closed += () =>
            {
                closed = true;
                Appearance.PreviewStudio(null);
                ApplyStudioLibraryLayout(_libSquareCells);
            };

            void Preview()
            {
                Appearance.PreviewStudio(showOriginal ? saved : draft);
                ApplyStudioLibraryLayout(_libSquareCells);
                preview.Children.Clear();
                foreach (var (title, colour) in new[] { ("Background", Palette.Background), ("Surface", Palette.Surface),
                         ("Accent", Palette.Accent), ("Focus", Palette.FocusRing) })
                    preview.Children.Add(new Border
                    {
                        Width = 96, Height = 44, Background = Palette.Paint(colour),
                        Child = new TextBlock { Text = title, HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            Foreground = Palette.Paint(StudioProfile.Contrast(0, (uint)(colour.R << 16 | colour.G << 8 | colour.B)) >= 4.5
                                ? Palette.Rgb(0) : Palette.Rgb(0xFFFFFF)) }
                    });
            }

            void Change(StudioProfile next)
            {
                if (!next.IsValid()) { ShowToast("Use a darker surface or a brighter accent and focus colour."); return; }
                if (draft == next) return;
                undo.Push(draft);
                redo.Clear();
                draft = next;
                showOriginal = false;
                Preview();
                panel.List.RefreshValues();
            }

            void Restore(Stack<StudioProfile> from, Stack<StudioProfile> to)
            {
                if (!from.TryPop(out var previous)) return;
                to.Push(draft);
                draft = previous;
                showOriginal = false;
                Preview();
                panel.List.RefreshValues();
            }

            void SaveNamed()
            {
                EditText("Name this appearance", "Profile name", draft.Name, name =>
                {
                    var named = draft with { Name = name ?? "" };
                    if (!named.IsValid()) { ShowToast("Enter a name up to 40 characters."); return; }
                    var profiles = StudioStore.Current.Profiles.ToList();
                    if (profiles.Any(p => p.Name.Equals(named.Name, StringComparison.OrdinalIgnoreCase)))
                    { ShowToast("Choose a unique profile name."); return; }
                    profiles.Add(named);
                    if (!StudioStore.Save(StudioStore.Current with { Profiles = profiles.ToArray() }))
                    { ShowToast("Could not save the profile. Check the profile limit and available storage."); return; }
                    Change(named);
                });
            }

            void OpenProfiles()
            {
                var list = new PadPanel(PanelSide.Full, "Appearance Studio", "Choose a profile", settingsRows: true);
                var rows = new List<PadRow> { PadRow.Section("Built-in presets") };
                foreach (var preset in StudioProfile.Presets)
                    rows.Add(new PadRow { Label = preset.Name, Invoke = () => { Change(preset); list.Back?.Invoke(); } });
                rows.Add(PadRow.Section("Saved profiles"));
                foreach (var profile in StudioStore.Current.Profiles)
                    rows.Add(new PadRow { Label = profile.Name, OpensPage = true, Invoke = () =>
                    {
                        var details = new PadPanel(PanelSide.Full, "Appearance Studio", profile.Name, settingsRows: true);
                        void UpdateProfiles(IEnumerable<StudioProfile> next)
                        {
                            if (!StudioStore.Save(StudioStore.Current with { Profiles = next.ToArray() }))
                            { ShowToast("Could not update the saved profiles."); return; }
                            details.Back?.Invoke();
                            list.Back?.Invoke();
                            OpenProfiles();
                        }
                        details.List.SetRows(new[]
                        {
                            new PadRow { Label = "Preview and edit", Invoke = () =>
                            { Change(profile); details.Back?.Invoke(); list.Back?.Invoke(); } },
                            new PadRow { Label = "Rename", Invoke = () => EditText("Rename profile", "Profile name", profile.Name, name =>
                            {
                                var renamed = profile with { Name = name ?? "" };
                                if (!renamed.IsValid() || StudioStore.Current.Profiles.Any(p => p != profile &&
                                    p.Name.Equals(renamed.Name, StringComparison.OrdinalIgnoreCase)))
                                { ShowToast("Enter a unique name up to 40 characters."); return; }
                                // Close the text editor before changing the page beneath it.
                                DispatcherQueue.TryEnqueue(() => UpdateProfiles(StudioStore.Current.Profiles.Select(p => p == profile ? renamed : p)));
                            }) },
                            new PadRow { Label = "Move up or down", Adjust = direction =>
                            {
                                var items = StudioStore.Current.Profiles.ToList();
                                int index = items.IndexOf(profile), to = index + direction;
                                if (index < 0 || to < 0 || to >= items.Count) return;
                                (items[index], items[to]) = (items[to], items[index]);
                                UpdateProfiles(items);
                            } },
                            new PadRow { Label = "Delete saved profile", Invoke = () => Confirm(PanelSide.Full,
                                $"Delete the saved profile “{profile.Name}”?", "Delete",
                                () => UpdateProfiles(StudioStore.Current.Profiles.Where(p => p != profile))) },
                        });
                        PushSettingsPage(details, profile.Name);
                    } });
                list.List.SetRows(rows);
                PushSettingsPage(list, "Profiles");
            }

            PadRow Colour(string name, Func<StudioProfile, uint?> get, Func<StudioProfile, uint?, StudioProfile> set, uint[] options) =>
                new()
                {
                    Label = name, Value = () => get(draft) is uint v ? $"#{v:X6}" : "Original",
                    Adjust = direction =>
                    {
                        var choices = new uint?[] { null }.Concat(options.Select(value => (uint?)value)).ToArray();
                        int i = Array.IndexOf(choices, get(draft));
                        Change(set(draft, choices[(Math.Max(i, 0) + direction + choices.Length) % choices.Length]));
                    },
                    Invoke = () => EditText(name, "#RRGGBB or blank for Original",
                        get(draft) is uint v ? $"#{v:X6}" : null, input =>
                        {
                            if (input == null) Change(set(draft, null));
                            else if (StudioProfile.TryHex(input, out uint value)) Change(set(draft, value));
                            else ShowToast("Enter a six-digit colour such as #82DFC8.");
                        }),
                };

            async void Import()
            {
                try
                {
                    var picker = new FileOpenPicker();
                    picker.FileTypeFilter.Add(".json");
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                    if (await picker.PickSingleFileAsync() is not { } file || closed) return;
                    var info = await file.GetBasicPropertiesAsync();
                    if (info.Size > StudioProfile.FileLimit) { ShowToast("This appearance profile is too large."); return; }
                    var profile = StudioJson.Import(await FileIO.ReadTextAsync(file));
                    if (closed) return;
                    if (profile != null) Change(profile);
                    else ShowToast("This file is not a valid Appearance Studio profile.");
                }
                catch (Exception ex) { DebugLogger.Log($"[Appearance Studio] Import: {ex.Message}"); ShowToast("Could not open the appearance profile."); }
            }

            async void Export()
            {
                var profile = draft;
                try
                {
                    var picker = new FileSavePicker { SuggestedFileName = "scarlett-appearance" };
                    picker.FileTypeChoices.Add("Appearance profile", new[] { ".json" });
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                    if (await picker.PickSaveFileAsync() is { } file && !closed)
                        await FileIO.WriteTextAsync(file, StudioJson.Export(profile));
                }
                catch (Exception ex) { DebugLogger.Log($"[Appearance Studio] Export: {ex.Message}"); ShowToast("Could not export the appearance profile."); }
            }

            void Fill()
            {
                var rows = new List<PadRow>
                {
                    new() { Label = "Profiles and presets", OpensPage = true, Invoke = OpenProfiles, Value = () => draft.Name },
                    new() { Label = "Search appearance controls", Value = () => query, Invoke = () =>
                        EditText("Find appearance controls", "Search by name", query, input =>
                        { query = input ?? ""; Fill(); }) },
                    new() { Label = "Show only changed settings", Value = () => changesOnly ? "On" : "Off",
                        Invoke = () => { changesOnly = !changesOnly; Fill(); } },
                    new() { Label = "Advanced surface colours", Value = () => advanced ? "On" : "Off",
                        Invoke = () => { advanced = !advanced; Fill(); } },
                };

                void AddColour(PadRow row, bool changed)
                {
                    if ((!changesOnly || changed) && row.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                        rows.Add(row);
                }

                if (advanced)
                {
                    AddColour(Colour("Background", p => p.Background, (p, v) => p with { Background = v },
                        [0x000000, 0x0C1422, 0x160B11, 0x100B22]), draft.Background != saved.Background);
                    AddColour(Colour("Panel surface", p => p.Surface, (p, v) => p with { Surface = v },
                        [0x151515, 0x172638, 0x321520, 0x251A3F]), draft.Surface != saved.Surface);
                }
                AddColour(Colour("Accent colour", p => p.Accent, (p, v) => p with { Accent = v },
                    [0x73E1D1, 0xFFA5AE, 0xC9ADFF, 0xFFEB76]), draft.Accent != saved.Accent);
                AddColour(Colour("Controller focus colour", p => p.Focus, (p, v) => p with { Focus = v },
                    [0xFFFFFF, 0xB5FBFF, 0xFFE0E5, 0xF2E4FF]), draft.Focus != saved.Focus);

                void AddOption(PadRow row, bool changed)
                {
                    if ((!changesOnly || changed) && row.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                        rows.Add(row);
                }

                AddOption(new PadRow { Label = "Library card density", Options = ["Original", "Large", "Compact"],
                    Selected = () => draft.LibraryColumns switch { 4 => 1, 8 => 2, _ => 0 },
                    Choose = i => Change(draft with { LibraryColumns = i switch { 1 => 4, 2 => 8, _ => null } }),
                    Detail = "Applies to the cover grid. Emulated cartridge cells retain their existing layout." },
                    draft.LibraryColumns != saved.LibraryColumns);
                AddOption(new PadRow { Label = "Motion", Options = ["Original", "Off", "Reduced", "Expressive"],
                    Selected = () => draft.MotionPercent switch { 0 => 1, 50 => 2, 125 => 3, _ => 0 },
                    Choose = i => Change(draft with { MotionPercent = i switch { 1 => 0, 2 => 50, 3 => 125, _ => null } }),
                    Detail = "Adjusts theme transition timings. Windows' animation preference takes priority." },
                    draft.MotionPercent != saved.MotionPercent);

                rows.AddRange(new PadRow[]
                {
                    new() { Label = "Before and after", Value = () => showOriginal ? "Saved" : "Draft",
                        Invoke = () => { showOriginal = !showOriginal; Preview(); panel.List.RefreshValues(); } },
                    new() { Label = "Undo appearance edit", Invoke = () => Restore(undo, redo) },
                    new() { Label = "Redo appearance edit", Invoke = () => Restore(redo, undo) },
                    new() { Label = "Restore Original Scarlett as draft", Invoke = () => Change(StudioProfile.Original) },
                    new() { Label = "Save draft as a named profile", Invoke = SaveNamed },
                    new() { Label = "Import profile into draft", Invoke = Import },
                    new() { Label = "Export draft profile", Invoke = Export },
                    new() { Label = "Apply appearance", Invoke = () =>
                    {
                        if (!StudioStore.Save(StudioStore.Current with { Active = draft == StudioProfile.Original ? null : draft }))
                        { ShowToast("Could not save the appearance."); return; }
                        panel.Back?.Invoke();
                    } },
                    new() { Label = "Cancel and restore saved appearance", Invoke = () => panel.Back?.Invoke() },
                });
                panel.List.SetRows(rows, Math.Clamp(panel.List.Index, 0, rows.Count - 1));
            }

            Fill();
            Preview();
            PushSettingsPage(panel, "Appearance Studio", "Preview colours, manage profiles, and apply an appearance.");
        }
    }
}
