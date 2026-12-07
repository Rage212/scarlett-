using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Scarlett.Pages
{
    public sealed partial class ShellPage
    {
        /// <summary>The map being edited: null = the default map, otherwise a game's own map.</summary>
        /// <summary>Whether this Ally's controller chip takes trigger actuation points.</summary>
        private static bool TriggersAdjustable => GameControllerMapping.TriggerRangesAvailable && AllyController.TriggersSupported == true;

        /// <summary>
        /// Trigger actuation, on Allys whose controller chip takes it: how far each trigger is pulled before it counts as
        /// fully pressed, for a map (null: the default map). A game's map copies the default the first time it's changed.
        /// </summary>
        private static IEnumerable<PadRow> TriggerRows(Game? map)
        {
            if (!TriggersAdjustable) yield break;
            yield return PadRow.Section(L10n.Get("Triggers"));
            foreach (var left in new[] { true, false }) yield return TriggerRow(map, left);
            if (map is Game game && GameControllerMapping.TriggersOf(game, inherit: false) != null)
                yield return new PadRow
                {
                    Label = L10n.Get("UseTheDefaultTriggers"), Glyph = "",
                    PreviewDetail = L10n.Get("UseTheDefaultTriggersDescription"),
                    Invoke = () => { SettingsStore.Data.GameTriggers.Remove(game.Key); SettingsStore.Save(); },
                };
        }

        /// <summary>One trigger's actuation point as a stepper, with the live trigger meter as its preview.</summary>
        private static PadRow TriggerRow(Game? map, bool left) => new PadRow
        {
            Label = L10n.Get(left ? "LeftTriggerActuation" : "RightTriggerActuation"),
            Glyph = "",
            PreviewDetail = L10n.Get("HowFarPullBeforeTriggerCounts"),
            Stepper = true,
            Value = () => TriggerValue(map, left),
            Fraction = () => (left ? TriggerPoints(map).Left : TriggerPoints(map).Right) / 100.0,
            Preview = () => new TriggerMeter(left, () => TriggerPoints(map)),
            Adjust = step => AdjustTrigger(map, left, step),
        };

        private Game? _mapGame;
        private enum PreviewMode { Auto, BuiltIn, Gamepad }
        private PreviewMode _controllerPreview;

        private static DeviceProfile MapDevice => DeviceProfile.Get(SettingsStore.Data.DeviceProfile);

        /// <summary>Whether Scarlett can show this device itself (an Ally's picture, a Legion Go's drawing), not just a gamepad.</summary>
        private static bool MapDeviceHasPicture => MapDevice.Ally != null || LegionDrawing.Has(MapDevice.Id);

        private DeviceProfile? MapPhotoProfile(GamepadInputId? button = null)
        {
            var device = MapDevice;
            if (button is { } id && AllyController.IsBackButton(id)) return device.Ally != null ? device : DeviceProfile.Detected;
            return _controllerPreview == PreviewMode.Gamepad ||
                (_controllerPreview == PreviewMode.Auto && MapDeviceHasPicture && ControllerMapPreview.HasExternalController())
                ? null : device;
        }

        /// <summary>Rows of Settings › Controller: the controller drawn, the map being edited, then every button.</summary>
        private IReadOnlyList<PadRow> ControllerSettingsRows()
        {
            var rows = new List<PadRow>
            {
                new()
                {
                    Label = L10n.Get("ControllerPreview"), Glyph = "",
                    Detail = !MapDeviceHasPicture ? "Standard gamepad layout. Choose a handheld model in Device settings."
                        : MapDevice.Ally != null ? "Auto shows a gamepad when one is connected. Choose Built-in to keep showing your Ally."
                        : "Auto shows a gamepad when one is connected. Choose Built-in to keep showing your Legion Go.",
                    Value = () => !MapDeviceHasPicture ? "Standard gamepad"
                        : _controllerPreview == PreviewMode.BuiltIn ? "Built-in" : _controllerPreview.ToString(),
                    Preview = () => ControllerMapPreview.Create(MapPhotoProfile()),
                    Adjust = !MapDeviceHasPicture ? null
                        : step => _controllerPreview = (PreviewMode)(((int)_controllerPreview + step + 3) % 3),
                },
                new()
                {
                    Label = L10n.Get("Editing"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("EditingDescription"),
                    Value = () => MapTitle(_mapGame),
                    Invoke = OpenMapChooser,
                },
            };
            rows.AddRange(ControllerButtonRows());
            rows.AddRange(TriggerRows());
            rows.Add(PadRow.Section("Profile files"));
            rows.Add(new PadRow { Label = "Import controller profile", Invoke = () => ImportControllerProfile(_mapGame) });
            rows.Add(new PadRow { Label = "Export controller profile", Invoke = () => ExportControllerProfile(_mapGame) });
            rows.Add(PadRow.Section(L10n.Get("Reset")));
            rows.Add(new PadRow
            {
                Label = L10n.Get("ClearThisMap"), Glyph = "",
                Detail = L10n.Get("ClearThisMapDescription"),
                Value = () => $"{CurrentMap()?.Count ?? 0} set",
                Invoke = () => Confirm(PanelSide.Full, L10n.Format("Clear0", MapTitle(_mapGame)), L10n.Get("Clear"), () =>
                {
                    var data = SettingsStore.Data;
                    if (_mapGame != null) { data.GameControllerMaps.Remove(_mapGame.Key); data.GamePadRemaps.Remove(_mapGame.Key); data.GameTriggers.Remove(_mapGame.Key); }
                    else
                    {
                        data.DefaultControllerMap.Clear();
                        data.DefaultTriggers = new TriggerRange();
                        foreach (var id in data.DefaultPadRemap.Keys.Where(k => !AllyController.IsBackButton(k)).ToList()) data.DefaultPadRemap.Remove(id);
                    }
                    SettingsStore.Save();
                    ActiveSettings?.Refresh();
                }),
            });
            return rows;
        }

        private async void ExportControllerProfile(Game? game)
        {
            var data = SettingsStore.Data;
            var keyboard = game == null ? data.DefaultControllerMap : data.GameControllerMaps.GetValueOrDefault(game.Key);
            var controller = game == null ? data.DefaultPadRemap : data.GamePadRemaps.GetValueOrDefault(game.Key);
            var triggers = game == null ? data.DefaultTriggers : data.GameTriggers.GetValueOrDefault(game.Key);
            var profile = new ControllerProfile(1, keyboard == null ? new() : new(keyboard),
                controller == null ? new() : new(controller), triggers?.Left, triggers?.Right);
            try
            {
                var picker = new FileSavePicker { SuggestedFileName = "scarlett-controller" };
                picker.FileTypeChoices.Add("Controller profile JSON", new[] { ".json" });
                WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                if (await picker.PickSaveFileAsync() is { } file) await FileIO.WriteTextAsync(file, profile.Export());
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Controller] profile export failed: {ex.Message}");
                ShowToast("Could not export the controller profile.");
            }
        }

        private async void ImportControllerProfile(Game? game)
        {
            var settings = ActiveSettings;
            try
            {
                var picker = new FileOpenPicker();
                picker.FileTypeFilter.Add(".json");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                if (await picker.PickSingleFileAsync() is not { } file || ActiveSettings != settings) return;
                var size = (await file.GetBasicPropertiesAsync()).Size;
                var profile = size <= ControllerProfile.MaximumFileSize
                    ? ControllerProfile.Parse(await FileIO.ReadTextAsync(file)) : null;
                if (profile == null) { ShowToast("Invalid controller profile."); return; }
                if (ActiveSettings != settings) return;
                Confirm(PanelSide.Full, $"Replace controller mappings in {MapTitle(game)}?", "Import", () =>
                {
                    ApplyControllerProfile(game, profile);
                    ActiveSettings?.Refresh();
                });
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Controller] profile import failed: {ex.Message}");
                ShowToast("Could not import the controller profile.");
            }
        }

        private static void ApplyControllerProfile(Game? game, ControllerProfile profile)
        {
            var data = SettingsStore.Data;
            var triggers = profile.LeftTrigger is int left && profile.RightTrigger is int right
                ? new TriggerRange { Left = left, Right = right } : null;
            if (game == null)
            {
                data.DefaultControllerMap = profile.Keyboard;
                data.DefaultPadRemap = profile.Controller;
                data.DefaultTriggers = triggers ?? new TriggerRange();
            }
            else
            {
                data.GameControllerMaps.Remove(game.Key);
                data.GamePadRemaps.Remove(game.Key);
                data.GameTriggers.Remove(game.Key);
                if (profile.Keyboard.Count > 0) data.GameControllerMaps[game.Key] = profile.Keyboard;
                if (profile.Controller.Count > 0) data.GamePadRemaps[game.Key] = profile.Controller;
                if (triggers != null) data.GameTriggers[game.Key] = triggers;
            }
            SettingsStore.Save();
        }

        /// <summary>Whether this Ally's controller chip takes trigger actuation points.</summary>
        private static bool TriggersAdjustable => GameControllerMapping.TriggerRangesAvailable && AllyController.TriggersSupported == true;

        /// <summary>
        /// Trigger actuation, on Allys whose controller chip takes it: how far each trigger is pulled before it counts as
        /// fully pressed. A game's map copies the default the first time it's changed.
        /// </summary>
        private IEnumerable<PadRow> TriggerRows()
        {
            if (!TriggersAdjustable) yield break;
            yield return PadRow.Section(L10n.Get("Triggers"));
            foreach (var left in new[] { true, false })
                yield return new PadRow
                {
                    Label = left ? "Left trigger actuation" : "Right trigger actuation",
                    Glyph = "\uE7FC",
                    PreviewDetail = L10n.Get("HowFarPullBeforeTriggerCounts")
                                    + "press, like a mouse click; Full press is the trigger's normal, whole pull. ‹ › changes it.",
                    Value = () => TriggerValue(_mapGame, left),
                    Fraction = () => (left ? TriggerPoints(_mapGame).Left : TriggerPoints(_mapGame).Right) / 100.0,
                    Preview = () => new TriggerMeter(left, () => TriggerPoints(_mapGame)),
                    Adjust = step => AdjustTrigger(_mapGame, left, step),
                };
            if (_mapGame is Game game && GameControllerMapping.TriggersOf(game, inherit: false) != null)
                yield return new PadRow
                {
                    Label = L10n.Get("UseTheDefaultTriggers"), Glyph = "\uE777",
                    PreviewDetail = L10n.Get("UseTheDefaultTriggersDescription"),
                    Invoke = () => { SettingsStore.Data.GameTriggers.Remove(game.Key); SettingsStore.Save(); ActiveSettings?.Refresh(); },
                };
        }

        internal static (int Left, int Right) TriggerPoints(Game? game) =>
            (GameControllerMapping.TriggersOf(game) ?? new TriggerRange()) is var t ? (t.Left, t.Right) : (100, 100);

        /// <summary>"Instant", "35%", "Full press", with "· default" when a game follows the default map.</summary>
        internal static string TriggerValue(Game? game, bool left)
        {
            var t = GameControllerMapping.TriggersOf(game) ?? new TriggerRange();
            bool inherited = game != null && GameControllerMapping.TriggersOf(game, inherit: false) == null;
            return TriggerRange.Describe(left ? t.Left : t.Right) + (inherited ? "  ·  default" : "");
        }

        /// <summary>Move a trigger's actuation point 5% (game = null: the default map) and write it to the chip.</summary>
        internal static void AdjustTrigger(Game? game, bool left, int step)
        {
            var data = SettingsStore.Data;
            var t = GameControllerMapping.TriggersOf(game)?.Copy() ?? new TriggerRange();
            if (left) t.Left += step * 5; else t.Right += step * 5;
            t = t.Clamped();
            if (game != null) data.GameTriggers[game.Key] = t; else data.DefaultTriggers = t;
            SettingsStore.Save();
        }

        private IEnumerable<PadRow> ControllerButtonRows()
        {
            bool hardwareRemaps = GameControllerMapping.HardwareRemappingAvailable;
            bool showBack = MapDevice.Ally != null || hardwareRemaps;
            var buttons = GameControllerMapping.Buttons.Where(binding => showBack || !AllyController.IsBackButton(binding.Id));
            foreach (var group in buttons.GroupBy(binding => LegacyButtonGroup(binding.Id)))
            {
                yield return PadRow.Section(group.Key);
                foreach (var binding in group)
                {
                    var id = binding.Id;
                    bool back = AllyController.IsBackButton(id);
                    yield return new PadRow
                    {
                        Label = ButtonName(id),
                        PreviewDetail = back && !hardwareRemaps ? "Assign this button in your device’s controller software."
                            : back ? "On the back of the grip. It can send a controller button or a keyboard key."
                            : hardwareRemaps ? "Choose what this button sends in games."
                            : "Choose a keyboard key to send when you press this button.",
                        Value = back && !hardwareRemaps ? null : () => Summary(id),
                        Preview = () => MapPreview(id, Binding(id).Key),
                        Invoke = back && !hardwareRemaps ? null : () => OpenButtonPage(id),
                    };
                }
            }
        }

        private FrameworkElement MapPreview(GamepadInputId id, int? key)
        {
            var mapped = GameControllerMapping.Buttons.Select(b => b.Id)
                .Where(b => (Binding(b).Key is int vk && vk != 0) || PadOutput(b) != Self(b)).ToHashSet();
            var parts = new List<string>();
            var output = PadOutput(id);
            if (output != Self(id)) parts.Add(output == GamepadInputId.Nothing ? "Nothing" : OutputName(output));
            if (key is int k && k != 0) parts.Add(KeyName(k));
            return ControllerMapPreview.Create(MapPhotoProfile(id), id, ButtonName(id),
                parts.Count > 0 ? string.Join(" + ", parts) : null, mapped);
        }

        /// <summary>"B", "B + F", "F", "—"… for a button in the map being edited.</summary>
        private string Summary(GamepadInputId id)
        {
            var parts = new List<string>();
            var output = PadOutput(id);
            bool back = AllyController.IsBackButton(id);
            if (output != Self(id) || back) parts.Add(output == GamepadInputId.Nothing ? (back ? "" : "Nothing") : OutputName(output));
            var (key, inherited) = Binding(id);
            if (key is int vk && vk != 0) parts.Add(KeyName(vk));
            parts.RemoveAll(string.IsNullOrEmpty);
            if (parts.Count == 0) return "—";
            bool fromDefault = _mapGame != null && inherited && !OwnPad(id).HasValue;
            return string.Join(" + ", parts) + (fromDefault ? "  ·  default" : "");
        }

        private void OpenButtonPage(GamepadInputId id)
        {
            string name = ButtonName(id);
            bool isGame = _mapGame != null, back = AllyController.IsBackButton(id), remappable = AllyController.Remappable.Contains(id);
            var panel = NewMappingPage(name);
            var rows = new List<PadRow>
            {
                PadRow.Section(isGame ? $"In {_mapGame!.Name}" : "In every game"),
            };
            if (GameControllerMapping.HardwareRemappingAvailable)
                rows.Add(new PadRow
                {
                    Label = L10n.Get("ControllerButton"), OpensPage = remappable, Enabled = remappable,
                    Detail = remappable
                        ? back ? "What the game sees when you press it." : "Send another controller button instead, or nothing."
                        : "The triggers can't be changed on the Ally's controller. A keyboard key still works.",
                    Value = () => PadOutput(id) == GamepadInputId.Nothing ? "Nothing" : PadOutput(id) == Self(id) ? OutputName(id) + " (itself)" : OutputName(PadOutput(id)),
                    Preview = () => MapPreview(id, Binding(id).Key),
                    Invoke = () => OpenOutputPicker(id),
                });
            rows.Add(new PadRow
            {
                Label = L10n.Get("KeyboardKey"), OpensPage = true,
                Detail = back && PadOutput(id) == GamepadInputId.Nothing ? "The controller types this key itself."
                    : GameControllerMapping.HardwareRemappingAvailable
                        ? "Typed while the button is held. If it sends another controller button, both buttons type the key."
                        : "Typed while the button is held.",
                Value = () => Binding(id).Key is int vk && vk != 0 ? KeyName(vk) : "None",
                Preview = () => MapPreview(id, Binding(id).Key),
                Invoke = () => OpenKeyPicker(id),
            });
            if (isGame)
                rows.Add(new PadRow
                {
                    Label = L10n.Get("UseTheDefaultMapForThisButton"), Glyph = "\uE777",
                    Detail = L10n.Get("RemovesThisGameSOwnSettingForTheButton"),
                    Invoke = () =>
                    {
                        SavePad(id, null);
                        Save(id, null);
                        panel.List.RefreshValues();
                    },
                });
            panel.List.SetRows(rows, 1);
            PushMappingPage(panel, name, back ? "A back button: any controller button or a keyboard key." : "What this button sends in games.");
        }

        private void OpenOutputPicker(GamepadInputId id)
        {
            bool isGame = _mapGame != null, back = AllyController.IsBackButton(id);
            var panel = NewMappingPage($"{ButtonName(id)} sends");
            var current = PadOutput(id);
            var rows = new List<PadRow> { PadRow.Section(L10n.Get("ControllerButton")) };
            if (isGame) rows.Add(Choice($"Use default ({OutputName(GameControllerMapping.OutputOf(null, id))})", null));
            if (!back) rows.Add(Choice(OutputName(id) + " (itself)", id));
            rows.Add(Choice(back ? "Nothing (or just a keyboard key)" : "Nothing", GamepadInputId.Nothing));
            rows.Add(PadRow.Section(L10n.Get("AnotherButton")));
            foreach (var o in AllyController.Outputs.Where(o => back || o != id)) rows.Add(Choice(OutputName(o), o));
            panel.List.SetRows(rows, Math.Max(0, rows.FindIndex(r => r.Glyph == "\uE73E")));
            PushMappingPage(panel, $"{ButtonName(id)} sends", "The game sees this button instead.");

            PadRow Choice(string label, GamepadInputId? value) => new()
            {
                Label = label,
                Glyph = (value == null ? !OwnPad(id).HasValue && isGame : OwnPad(id) is { } own ? own == value : !isGame && value == current) ? "\uE73E" : null,
                Preview = () => MapPreview(id, Binding(id).Key),
                Invoke = () =>
                {
                    SavePad(id, value);
                    panel.Back?.Invoke();
                },
            };
        }

        private GamepadInputId Self(GamepadInputId id) => AllyController.IsBackButton(id) ? GamepadInputId.Nothing : id;

        /// <summary>The controller output in the map being edited (a game's map falls back to the default).</summary>
        private GamepadInputId PadOutput(GamepadInputId id) => GameControllerMapping.OutputOf(_mapGame, id);

        /// <summary>The map being edited's own controller output for a button, if it sets one.</summary>
        private GamepadInputId? OwnPad(GamepadInputId id)
        {
            var settings = SettingsStore.Data;
            var map = _mapGame == null ? settings.DefaultPadRemap
                : settings.GamePadRemaps.TryGetValue(_mapGame.Key, out var m) ? m : null;
            return map != null && map.TryGetValue(id, out var o) ? o : null;
        }

        /// <summary>value: an output; null = remove (follow the default, or the button itself in the default map).</summary>
        private void SavePad(GamepadInputId id, GamepadInputId? value)
        {
            var settings = SettingsStore.Data;
            Dictionary<GamepadInputId, GamepadInputId> map;
            if (_mapGame == null) map = settings.DefaultPadRemap;
            else if (!settings.GamePadRemaps.TryGetValue(_mapGame.Key, out map!))
                settings.GamePadRemaps[_mapGame.Key] = map = new Dictionary<GamepadInputId, GamepadInputId>();
            if (value is { } v && !(_mapGame == null && v == Self(id))) map[id] = v;
            else map.Remove(id);
            if (_mapGame != null && map.Count == 0) settings.GamePadRemaps.Remove(_mapGame.Key);
            SettingsStore.Save();
        }

        private static string OutputName(GamepadInputId id) => id switch
        {
            GamepadInputId.Nothing => "Nothing",
            GamepadInputId.A or GamepadInputId.B or GamepadInputId.X or GamepadInputId.Y => id.ToString(),
            _ => GameControllerMapping.Buttons.First(b => b.Id == id).Label,
        };

        /// <summary>In the in-game menu: the button list for a game (or the default map) on its own page.</summary>
        private void OpenLegacyControllerMap(Game? game)
        {
            _mapGame = game;
            string title = MapTitle(game);
            var panel = NewMappingPage(title);
            panel.List.SetRows(ControllerButtonRows().ToList(), 1);
            if (_menuOpen)
            {
                var preview = new ContentControl { VerticalAlignment = VerticalAlignment.Top, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                panel.SetListPreview(preview);
                void UpdatePreview() => preview.Content = panel.List.Current?.Preview?.Invoke();
                panel.List.Updated += UpdatePreview;
                UpdatePreview();
            }
            PushMappingPage(panel, title, "Keyboard keys sent alongside controller buttons.");
        }

        private void OpenLegacyMapChooser()
        {
            var settings = SettingsStore.Data;
            var panel = NewMappingPage("Choose a map");
            var rows = new List<PadRow>
            {
                PadRow.Section(L10n.Get("AllGames")),
                MapRow(null),
                PadRow.Section(L10n.Get("GamesWithTheirOwnMap")),
            };
            var games = LibraryService.Games.Where(game => !game.IsApp)
                .OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var custom = games.Where(game => settings.GameControllerMaps.ContainsKey(game.Key) || settings.GamePadRemaps.ContainsKey(game.Key)).ToList();
            if (custom.Count == 0) rows.Add(new PadRow { Label = L10n.Get("NoneYet"), Enabled = false });
            rows.AddRange(custom.Select(MapRow));
            rows.Add(PadRow.Section(L10n.Get("MakeAMapForAGame")));
            rows.AddRange(games.Except(custom).Select(MapRow));
            int focus = Math.Max(0, rows.FindIndex(row => row.Glyph == ""));
            panel.List.SetRows(rows, focus);
            PushMappingPage(panel, "Choose a map", "Pick the default map or a game.");

            PadRow MapRow(Game? game) => new()
            {
                Label = game?.Name ?? "Default map",
                PreviewDetail = game == null ? "Used by every game without its own map." : game.SourceLabel,
                Glyph = game?.Key == _mapGame?.Key ? "" : null,
                Value = () => game == null ? $"{settings.DefaultControllerMap.Count} set"
                    : MapTitle(game).Contains("changed") ? MapTitle(game).Split("·").Last().Trim() : "",
                Invoke = () =>
                {
                    _mapGame = game;
                    panel.Back?.Invoke();
                },
            };
        }

        private void OpenKeyPicker(GamepadInputId id)
        {
            bool isGame = _mapGame != null;
            string name = ButtonName(id);
            var panel = NewMappingPage($"{name} sends");
            var picker = new KeyPicker(() => Binding(id).Key is int vk && vk != 0 ? vk : null)
            {
                Margin = new Thickness(4, 4, 0, 0), VerticalAlignment = VerticalAlignment.Top,
            };
            panel.SetBody(picker);
            panel.Preview = () => MapPreview(id, Binding(id).Key);
            panel.SettingsHints = isGame
                ? new[] { ("✥", "Move"), ("A", L10n.Get("Pick")), ("X", L10n.Get("Unmapped")), ("Y", L10n.Get("UseDefault")), ("LT / RT", "More keys"), ("B", L10n.Get("Back")) }
                : new[] { ("✥", "Move"), ("A", L10n.Get("Pick")), ("X", L10n.Get("Clear")), ("LT / RT", "More keys"), ("B", L10n.Get("Back")) };
            panel.SetHints(panel.SettingsHints);

            void Done(int? key)
            {
                Save(id, key);
                picker.Refresh();
                panel.Back?.Invoke();
            }
            picker.Picked += vk => Done(vk);
            picker.Moved += () => panel.List.RefreshValues();
            panel.ExtraInput = button => button switch
            {
                PadButton.X => Run(() => Done(isGame ? 0 : null)),
                PadButton.Y when isGame => Run(() => Done(null)),
                PadButton.B => false,
                _ => picker.Handle(button),
            };
            PushMappingPage(panel, $"{name} sends",
                isGame ? $"Only for {_mapGame!.Name}. Y goes back to the default map's key." : "For every game without its own map.");

            static bool Run(Action action) { action(); return true; }
        }

        // ------------------------------------------------------------------ map data

        private Dictionary<GamepadInputId, int>? CurrentMap()
        {
            var settings = SettingsStore.Data;
            if (_mapGame == null) return settings.DefaultControllerMap;
            return settings.GameControllerMaps.TryGetValue(_mapGame.Key, out var map) ? map : null;
        }

        /// <summary>The key a button sends in the map being edited; inherited = it comes from the default map.</summary>
        private (int? Key, bool Inherited) Binding(GamepadInputId id)
        {
            var settings = SettingsStore.Data;
            if (_mapGame != null && settings.GameControllerMaps.TryGetValue(_mapGame.Key, out var own) && own.TryGetValue(id, out var key))
                return (key, false);
            bool has = settings.DefaultControllerMap.TryGetValue(id, out var fallback);
            return (has ? fallback : null, _mapGame != null && has);
        }

        /// <summary>key: a virtual-key code; 0 = unmapped for this game; null = remove (follow the default).</summary>
        private void Save(GamepadInputId id, int? key)
        {
            var settings = SettingsStore.Data;
            var map = settings.DefaultControllerMap;
            if (_mapGame != null && !settings.GameControllerMaps.TryGetValue(_mapGame.Key, out map!))
                settings.GameControllerMaps[_mapGame.Key] = map = new Dictionary<GamepadInputId, int>();
            if (key is int value && (value != 0 || _mapGame != null)) map[id] = value;
            else map.Remove(id);
            if (_mapGame != null && map.Count == 0) settings.GameControllerMaps.Remove(_mapGame.Key);
            SettingsStore.Save();
        }

        private string MapTitle(Game? game)
        {
            if (game == null) return "Default map";
            int n = (SettingsStore.Data.GameControllerMaps.TryGetValue(game.Key, out var map) ? map.Count : 0)
                + (SettingsStore.Data.GamePadRemaps.TryGetValue(game.Key, out var pads) ? pads.Count : 0);
            return n > 0 ? $"{game.Name}  ·  {n} changed" : game.Name;
        }

        private static string ButtonName(GamepadInputId id) => id switch
        {
            GamepadInputId.A or GamepadInputId.B or GamepadInputId.X or GamepadInputId.Y => $"{id} button",
            _ => GameControllerMapping.Buttons.First(b => b.Id == id).Label,
        };

        private static string LegacyButtonGroup(GamepadInputId id) => id switch
        {
            GamepadInputId.A or GamepadInputId.B or GamepadInputId.X or GamepadInputId.Y => "Face buttons",
            GamepadInputId.LB or GamepadInputId.RB or GamepadInputId.LT or GamepadInputId.RT => "Bumpers and triggers",
            GamepadInputId.LS or GamepadInputId.RS => "Stick clicks",
            GamepadInputId.BackLeft or GamepadInputId.BackRight => "Back buttons",
            _ => "D-pad",
        };

        private static string KeyName(int vk) =>
            KeyPicker.NameOf(vk) ?? $"Key 0x{vk:X2}";

        private static PadPanel NewMappingPage(string title)
        {
            var panel = new PadPanel(PanelSide.Full, L10n.Get("Controller"), title, settingsRows: true);
            panel.List.ItemHeight = 42;
            return panel;
        }

        private void PushMappingPage(PadPanel panel, string title, string? detail, bool wide = false)
        {
            if (_menuOpen) Push(panel, GameMenuOverlay);
            else PushSettingsPage(panel, title, detail, wide);
        }
    }
}
