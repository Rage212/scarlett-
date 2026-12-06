using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Scarlett.Pages
{
    public sealed partial class ShellPage
    {
        private async void ExportAppearanceProfile()
        {
            try
            {
                var d = SettingsStore.Data;
                var json = new JsonObject
                {
                    ["version"] = 1,
                    ["palette"] = JsonNode.Parse((Appearance.Palette ?? ThemePalette.Original).ToJson()),
                    ["cardSize"] = Math.Clamp(d.LibraryCardSize, -1, 1),
                    ["sounds"] = d.Sounds,
                    ["startupSound"] = d.LauncherStartupSound
                };
                var picker = new FileSavePicker { SuggestedFileName = "scarlett-appearance" };
                picker.FileTypeChoices.Add("Appearance profile", new[] { ".json" });
                WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                var file = await picker.PickSaveFileAsync();
                if (file != null) await FileIO.WriteTextAsync(file, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { DebugLogger.Log($"[AppearanceProfile] export: {ex.Message}"); ShowToast("Could not export appearance profile."); }
        }

        private async void ImportAppearanceProfile()
        {
            try
            {
                var picker = new FileOpenPicker();
                picker.FileTypeFilter.Add(".json");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;
                if ((await file.GetBasicPropertiesAsync()).Size > 32768) { ShowToast("Appearance profile is too large."); return; }
                using var json = JsonDocument.Parse(await FileIO.ReadTextAsync(file), new JsonDocumentOptions { MaxDepth = 8 });
                var root = json.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int v) || v != 1 ||
                    !root.TryGetProperty("palette", out var paletteElement) || ThemePalette.Parse(paletteElement.GetRawText()) is not { } palette ||
                    !root.TryGetProperty("cardSize", out var size) || size.ValueKind != JsonValueKind.Number || !size.TryGetInt32(out int cardSize) || cardSize < -1 || cardSize > 1 ||
                    !root.TryGetProperty("sounds", out var sounds) || sounds.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                    !root.TryGetProperty("startupSound", out var startup) || startup.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                { ShowToast("Invalid appearance profile."); return; }
                bool enableSounds = sounds.GetBoolean(), enableStartup = startup.GetBoolean();
                Confirm(PanelSide.Full, "Replace your palette, card size and sound preferences with this profile?", "Apply profile", () =>
                {
                    var d = SettingsStore.Data;
                    d.CustomThemeJson = palette.ToJson();
                    d.LibraryCardSize = cardSize;
                    d.Sounds = enableSounds;
                    d.LauncherStartupSound = enableStartup;
                    ElementSoundPlayer.State = enableSounds ? ElementSoundPlayerState.On : ElementSoundPlayerState.Off;
                    ApplyLibraryCardSize();
                    SelectAppearance("custom");
                });
            }
            catch (Exception ex) { DebugLogger.Log($"[AppearanceProfile] import: {ex.Message}"); ShowToast("Could not import appearance profile."); }
        }

        private async void ImportLocalOverlayPlugin()
        {
            try
            {
                var picker = new FileOpenPicker();
                picker.FileTypeFilter.Add(".json");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;
                if ((await file.GetBasicPropertiesAsync()).Size > 2048) { ShowToast("Plugin manifest is too large."); return; }
                using var json = JsonDocument.Parse(await FileIO.ReadTextAsync(file), new JsonDocumentOptions { MaxDepth = 4 });
                if (OverlayPlugin.Parse(json.RootElement) is not { } plugin) { ShowToast("Invalid API 1 declarative plugin."); return; }
                OpenCataloguePlugin(plugin, RefreshPlugins);
            }
            catch (Exception ex) { DebugLogger.Log($"[PluginImport] {ex.Message}"); ShowToast("Could not import the plugin."); }
        }
    }
}
