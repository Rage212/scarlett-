using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.IO;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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

        private string? _studioWallpaperId;

        private async void RefreshStudioWallpaper()
        {
            var profile = Appearance.Studio;
            string? id = _tab switch
            {
                Tab.Home when profile?.WallpaperScope != "library" => profile?.Wallpaper,
                Tab.Library when profile?.WallpaperScope is "library" or "both" => profile?.Wallpaper,
                _ => null,
            };
            StudioWallpaper.Opacity = (profile?.WallpaperStrength ?? 15) / 100d;
            StudioWallpaper.Stretch = profile?.WallpaperFit == true ? Stretch.Uniform : Stretch.UniformToFill;
            if (_studioWallpaperId == id) return;
            _studioWallpaperId = id;
            StudioWallpaper.Source = null;
            StudioWallpaperLayer.Visibility = Visibility.Collapsed;
            if (id == null) return;
            try
            {
                var image = await StudioAssets.LoadWallpaperAsync(id);
                if (_studioWallpaperId != id || image == null) return;
                StudioWallpaper.Source = image;
                StudioWallpaperLayer.Visibility = Visibility.Visible;
            }
            catch (Exception ex) { DebugLogger.Log($"[Appearance Studio] Wallpaper unavailable: {ex.GetType().Name}"); }
        }

        private (string? Tiles, string? Resume, int? Count) _studioHome;

        private void ApplyStudioLayout()
        {
            var profile = Appearance.Studio;
            RefreshStudioWallpaper();
            ApplyStudioLibraryLayout(_libSquareCells);
            LibGrid.SetStudioRing(profile?.RingWidth, profile?.RingRadius);
            RowRing.BorderThickness = new Thickness(profile?.RingWidth ?? Shape.FocusRingWidthLarge);
            RowRing.CornerRadius = profile?.RingRadius is int radius ? new CornerRadius(radius) : Shape.CornerXL;

            var home = (profile?.HomeTiles, profile?.ResumePlacement, profile?.RecentCount);
            if (_studioHome == home) return;
            _studioHome = home;
            _homeDirty = true;
            QrStrip.Tag = null;
            _qrMembers = null;
            if (!_homePresenting) return;
            RefreshQuickResumeUi();
            if (_homeDirty) RebuildHome();
        }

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
            var wallpaperSample = new Image { Height = 78, Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
            panel.Extra = new StackPanel { Children = { preview, wallpaperSample } };
            string? sampleId = null;
            async void PreviewWallpaper(string? id)
            {
                if (sampleId == id) return;
                sampleId = id;
                wallpaperSample.Source = null;
                wallpaperSample.Visibility = Visibility.Collapsed;
                if (id == null) return;
                try
                {
                    var image = id == _studioWallpaperId && StudioWallpaper.Source is { } existing
                        ? existing : await StudioAssets.LoadWallpaperAsync(id);
                    if (closed || sampleId != id || image == null) return;
                    wallpaperSample.Source = image;
                    wallpaperSample.Visibility = Visibility.Visible;
                }
                catch (Exception ex) { DebugLogger.Log($"[Appearance Studio] Wallpaper preview: {ex.GetType().Name}"); }
            }
            panel.Closed += () =>
            {
                closed = true;
                Appearance.PreviewStudio(null);
                ApplyStudioLayout();
            };

            void Preview()
            {
                var shown = showOriginal ? saved : draft;
                Appearance.PreviewStudio(shown);
                PreviewWallpaper(shown.Wallpaper);
                ApplyStudioLayout();
                preview.Children.Clear();
                foreach (var (title, colour) in new[] { ("Background", Palette.Background), ("Surface", Palette.Surface),
                         ("Accent", Palette.Accent), ("Focus", Palette.FocusRing) })
                    preview.Children.Add(new Border
                    {
                        Width = 96, Height = 44, Background = Palette.Paint(colour),
                        BorderThickness = title == "Focus" ? new Thickness(draft.RingWidth ?? 3) : new Thickness(0),
                        CornerRadius = title == "Focus" ? new CornerRadius(draft.RingRadius ?? 12) : Shape.CornerMedium,
                        BorderBrush = Palette.Paint(Palette.Background),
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
                if (changesOnly) Fill();
                else panel.List.RefreshValues();
            }

            void Restore(Stack<StudioProfile> from, Stack<StudioProfile> to)
            {
                if (!from.TryPop(out var previous)) return;
                to.Push(draft);
                draft = previous;
                showOriginal = false;
                Preview();
                if (changesOnly) Fill();
                else panel.List.RefreshValues();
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
                    ShowToast("Saved appearance profile.");
                }, savedToast: false);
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
                            }, savedToast: false) },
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
                        }, savedToast: false),
                };

            async void PickWallpaper()
            {
                try
                {
                    var picker = new FileOpenPicker();
                    foreach (string extension in new[] { ".png", ".jpg", ".jpeg" }) picker.FileTypeFilter.Add(extension);
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                    if (await picker.PickSingleFileAsync() is not { } file || closed) return;
                    var bytes = await StudioAssets.ReadSelectedAsync(file, StudioBundle.ImageLimit);
                    string? id = bytes == null ? null : await StudioAssets.StoreWallpaperAsync(bytes);
                    if (closed) return;
                    if (id == null) ShowToast("Choose a PNG or JPEG within the wallpaper size and storage limits.");
                    else Change(draft with { Wallpaper = id });
                }
                catch (Exception ex) { DebugLogger.Log($"[Appearance Studio] Wallpaper import: {ex.GetType().Name}"); ShowToast("Could not use this wallpaper."); }
            }

            async void TransferBundle(bool importing)
            {
                try
                {
                    if (importing)
                    {
                        var picker = new FileOpenPicker();
                        picker.FileTypeFilter.Add(".zip");
                        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                        if (await picker.PickSingleFileAsync() is not { } file || closed) return;
                        var bytes = await StudioAssets.ReadSelectedAsync(file, StudioBundle.ArchiveLimit);
                        var bundle = bytes == null ? null : StudioBundle.Read(bytes);
                        if (bundle is not { } value || await StudioAssets.StoreWallpaperAsync(value.Wallpaper) != value.Profile.Wallpaper)
                        { ShowToast("This theme bundle is invalid or exceeds the wallpaper limits."); return; }
                        if (!closed) Change(value.Profile);
                    }
                    else
                    {
                        var profile = draft;
                        if (profile.Wallpaper is not { } id) { ShowToast("Select a wallpaper first, or export settings as JSON."); return; }
                        var picker = new FileSavePicker { SuggestedFileName = "scarlett-appearance" };
                        picker.FileTypeChoices.Add("Scarlett theme bundle", new[] { ".zip" });
                        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                        if (await picker.PickSaveFileAsync() is not { } file || closed) return;
                        var bytes = await Task.Run(() => StudioAssets.ReadManaged(id));
                        if (bytes == null) { ShowToast("The wallpaper file is missing or invalid."); return; }
                        await FileIO.WriteBytesAsync(file, StudioBundle.Write(profile, bytes));
                    }
                }
                catch (Exception ex) { DebugLogger.Log($"[Appearance Studio] Bundle: {ex.GetType().Name}"); ShowToast("Could not transfer the theme bundle."); }
            }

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
                        await FileIO.WriteTextAsync(file, StudioJson.Export(profile with { Wallpaper = null }));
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
                        { query = input ?? ""; Fill(); }, savedToast: false) },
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

                string?[] tileChoices = [null, .. HomeTheme.All.Select(theme => theme.Id)];
                string?[] positions = [null, .. QuickResumePositions];
                AddOption(new PadRow { Label = "Home game artwork layout",
                    Options = ["Use Home setting", .. HomeTheme.All.Select(theme => theme.Title)],
                    Selected = () => Array.IndexOf(tileChoices, draft.HomeTiles),
                    Choose = i => Change(draft with { HomeTiles = tileChoices[i] }),
                    PreviewOption = i => HomePreview(draft.ResumePlacement ?? SettingsStore.Data.HomeQuickResume,
                        HomeTheme.FromId(tileChoices[i] ?? SettingsStore.Data.HomeTileStyle)) },
                    draft.HomeTiles != saved.HomeTiles);
                AddOption(new PadRow { Label = "Quick Resume placement", Options = ["Use Home setting", .. QuickResumePositionLabels()],
                    Selected = () => Array.IndexOf(positions, draft.ResumePlacement),
                    Choose = i => Change(draft with { ResumePlacement = positions[i] }),
                    PreviewOption = i => HomePreview(positions[i] ?? SettingsStore.Data.HomeQuickResume,
                        HomeTheme.FromId(draft.HomeTiles ?? SettingsStore.Data.HomeTileStyle)) },
                    draft.ResumePlacement != saved.ResumePlacement);
                AddOption(new PadRow { Label = "Recent games shown", Stepper = true,
                    Value = () => draft.RecentCount?.ToString() ?? "Use Home setting",
                    Adjust = direction =>
                    {
                        int count = (draft.RecentCount ?? SettingsStore.Data.RecentCount) + direction;
                        Change(draft with { RecentCount = count is >= 3 and <= 30 ? count : null });
                    } }, draft.RecentCount != saved.RecentCount);
                AddOption(new PadRow { Label = "Focus ring width", Options = ["Original", "2 px", "4 px", "6 px"],
                    Selected = () => draft.RingWidth switch { 2 => 1, 4 => 2, 6 => 3, _ => 0 },
                    Choose = i => Change(draft with { RingWidth = i > 0 ? 2 * i : null }) }, draft.RingWidth != saved.RingWidth);
                AddOption(new PadRow { Label = "Focus ring corners", Options = ["Original", "Square", "Rounded", "Extra rounded"],
                    Selected = () => draft.RingRadius switch { 0 => 1, 12 => 2, 24 => 3, _ => 0 },
                    Choose = i => Change(draft with { RingRadius = i > 0 ? 12 * (i - 1) : null }) }, draft.RingRadius != saved.RingRadius);

                AddOption(new PadRow { Label = "Choose a wallpaper", OpensPage = true, Invoke = PickWallpaper,
                    Value = () => draft.Wallpaper == null ? "None" : "Custom PNG or JPEG",
                    Detail = "Import a local image up to 8 MB. Wallpapers are dimmed for readability." },
                    draft.Wallpaper != saved.Wallpaper);
                AddOption(new PadRow { Label = "Wallpaper surfaces", Options = ["Home", "Library", "Home and Library"],
                    Selected = () => draft.WallpaperScope switch { "library" => 1, "both" => 2, _ => 0 },
                    Choose = i => Change(draft with { WallpaperScope = i switch { 1 => "library", 2 => "both", _ => null } }) },
                    draft.WallpaperScope != saved.WallpaperScope);
                AddOption(new PadRow { Label = "Wallpaper intensity", Options = ["Subtle", "Standard", "Strong"],
                    Selected = () => draft.WallpaperStrength switch { 10 => 0, 18 => 2, _ => 1 },
                    Choose = i => Change(draft with { WallpaperStrength = i switch { 0 => 10, 2 => 18, _ => null } }) },
                    draft.WallpaperStrength != saved.WallpaperStrength);
                AddOption(new PadRow { Label = "Wallpaper sizing", Options = ["Fill", "Fit"],
                    Selected = () => draft.WallpaperFit ? 1 : 0,
                    Choose = i => Change(draft with { WallpaperFit = i == 1 }) }, draft.WallpaperFit != saved.WallpaperFit);
                AddOption(new PadRow { Label = "Remove wallpaper from draft", Invoke = () => Change(draft with { Wallpaper = null }) },
                    draft.Wallpaper != saved.Wallpaper);
                string?[] hudPositions = [null, "top-left", "top", "top-right", "bottom-left", "bottom-right"];
                string?[] hudSizes = [null, "S", "M", "L"];
                int?[] hudOpacities = [null, 60, 75, 90];
                int?[] soundVolumes = [null, 0, 25, 50, 75, 100];
                AddOption(new PadRow { Label = "Performance HUD position",
                    Options = ["Use Overlay setting", "Top left", "Top centre", "Top right", "Bottom left", "Bottom right"],
                    Selected = () => Array.IndexOf(hudPositions, draft.HudPosition),
                    Choose = i => Change(draft with { HudPosition = hudPositions[i] }) }, draft.HudPosition != saved.HudPosition);
                AddOption(new PadRow { Label = "Performance HUD size", Options = ["Use Overlay setting", "Small", "Medium", "Large"],
                    Selected = () => Array.IndexOf(hudSizes, draft.HudSize),
                    Choose = i => Change(draft with { HudSize = hudSizes[i] }) }, draft.HudSize != saved.HudSize);
                AddOption(new PadRow { Label = "Performance HUD background opacity", Options = ["Original", "60%", "75%", "90%"],
                    Selected = () => Array.IndexOf(hudOpacities, draft.HudOpacity),
                    Choose = i => Change(draft with { HudOpacity = hudOpacities[i] }) }, draft.HudOpacity != saved.HudOpacity);
                AddOption(new PadRow { Label = "Interface sound volume", Options = ["Original", "Muted", "25%", "50%", "75%", "100%"],
                    Selected = () => Array.IndexOf(soundVolumes, draft.SoundVolume),
                    Choose = i => Change(draft with { SoundVolume = soundVolumes[i] }),
                    Detail = "Adjusts Scarlett's interface sounds when they are enabled. Game volume is unaffected." },
                    draft.SoundVolume != saved.SoundVolume);
                rows.AddRange(new PadRow[]
                {
                    new() { Label = "Before and after", Value = () => showOriginal ? "Saved" : "Draft",
                        Invoke = () => { showOriginal = !showOriginal; Preview(); panel.List.RefreshValues(); } },
                    new() { Label = "Undo appearance edit", Invoke = () => Restore(undo, redo) },
                    new() { Label = "Redo appearance edit", Invoke = () => Restore(redo, undo) },
                    new() { Label = "Restore Original Scarlett as draft", Invoke = () => Change(StudioProfile.Original) },
                    new() { Label = "Save draft as a named profile", Invoke = SaveNamed },
                    new() { Label = "Import profile into draft", Invoke = Import },
                    new() { Label = "Export draft settings as JSON", Invoke = Export },
                    new() { Label = "Import theme bundle", Invoke = () => TransferBundle(true) },
                    new() { Label = "Export theme bundle with wallpaper", Invoke = () => TransferBundle(false) },
                    new() { Label = "Apply appearance", Invoke = () =>
                    {
                        if (!StudioStore.Save(StudioStore.Current with { Active = draft == StudioProfile.Original ? null : draft }))
                        { ShowToast("Could not save the appearance."); return; }
                        panel.Back?.Invoke();
                    } },
                    new() { Label = "Cancel and restore saved appearance", Invoke = () => panel.Back?.Invoke() },
                });
                string? focused = panel.List.Current?.Label;
                int matching = rows.FindIndex(row => row.Label == focused);
                panel.List.SetRows(rows, matching >= 0 ? matching : Math.Clamp(panel.List.Index, 0, rows.Count - 1));
            }

            Fill();
            Preview();
            PushSettingsPage(panel, "Appearance Studio", "Preview colours, manage profiles, and apply an appearance.");
        }
    }
}
