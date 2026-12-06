using Scarlett.Controls;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Pages
{
    public sealed partial class ShellPage
    {
        private bool _loadingPlugins;

        private PadRow[] PluginRows()
        {
            var d = SettingsStore.Data;
            var rows = new List<PadRow>
            {
                new() { Label = "Browse repository catalogue", Invoke = BrowsePlugins },
                new() { Label = "Plugin safe mode", Value = () => d.PluginSafeMode ? "On" : "Off",
                    Adjust = _ => { d.PluginSafeMode = !d.PluginSafeMode; SettingsStore.Save(); } },
            };
            foreach (var id in d.Plugins.Keys)
            {
                var plugin = PluginCatalogue.Installed(id);
                rows.Add(new PadRow { Label = plugin?.Name ?? id,
                    Value = () => d.EnabledPlugins.Contains(id) ? "Enabled" : "Disabled",
                    Invoke = () => ManagePlugin(id) });
            }
            return rows.ToArray();
        }

        private void RefreshPlugins() => ActiveSettings?.ReplaceCategoryRows("Plugins", PluginRows());

        private void ManagePlugin(string id)
        {
            var settings = SettingsStore.Data;
            var plugin = PluginCatalogue.Installed(id);
            var panel = new PadPanel(PanelSide.Full, "", plugin?.Name ?? id, settingsRows: true);
            var rows = new List<PadRow>();
            if (plugin != null)
            {
                rows.Add(new() { Label = "Enable or disable", Detail = $"Version {plugin.Version} · permission: {plugin.Permission}",
                    Value = () => settings.EnabledPlugins.Contains(id) ? "Enabled" : "Disabled",
                    Adjust = _ =>
                    {
                        if (!settings.EnabledPlugins.Remove(id)) settings.EnabledPlugins.Add(id);
                        SettingsStore.Save();
                        RefreshPlugins();
                    } });
                rows.Add(new() { Label = "Pin to overlay top bar",
                    Detail = "Enabled plugins appear in the LB/RB tab sequence when you reopen the overlay.",
                    Value = () => settings.PinnedOverlayPlugins.Contains(id) ? "Pinned" : "Unpinned",
                    Adjust = _ =>
                    {
                        if (!settings.PinnedOverlayPlugins.Remove(id)) settings.PinnedOverlayPlugins.Add(id);
                        SettingsStore.Save();
                    } });
            }
            rows.Add(new() { Label = "Uninstall", Invoke = () =>
            {
                settings.EnabledPlugins.Remove(id);
                settings.Plugins.Remove(id);
                settings.PinnedOverlayPlugins.Remove(id);
                SettingsStore.Save();
                panel.Back?.Invoke();
                RefreshPlugins();
            } });
            panel.List.SetRows(rows);
            PushSettingsPage(panel, plugin?.Name ?? id);
        }

        private async void BrowsePlugins()
        {
            var settings = ActiveSettings;
            if (_loadingPlugins || settings == null) return;
            _loadingPlugins = true;
            try
            {
                ShowToast("Loading plugin catalogue…", spinner: true);
                var entries = await PluginCatalogue.FetchAsync();
                if (settings != ActiveSettings) return;
                var panel = new PadPanel(PanelSide.Full, "", "Plugin catalogue", settingsRows: true);
                panel.List.SetRows(entries.Select(plugin =>
                {
                    var old = PluginCatalogue.Installed(plugin.Id);
                    bool install = old == null || old.Version < plugin.Version;
                    return new PadRow
                    {
                        Label = plugin.Name, Value = () => install ? (old == null ? "Install" : "Update") : "Installed",
                        Detail = $"Version {plugin.Version} · permission: {plugin.Permission}. {plugin.Description}",
                        Enabled = install,
                        Invoke = () => Confirm(PanelSide.Full, $"Install {plugin.Name} {plugin.Version}? Permission: {plugin.Permission}. It will be disabled until you enable it.", "Install", () =>
                        {
                            SettingsStore.Data.Plugins[plugin.Id] = plugin.Json;
                            SettingsStore.Data.EnabledPlugins.Remove(plugin.Id);
                            SettingsStore.Save();
                            panel.Back?.Invoke();
                            RefreshPlugins();
                        }),
                    };
                }));
                PushSettingsPage(panel, "Plugin catalogue");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Plugins] catalogue unavailable: {ex.Message}");
                ShowToast("Plugin catalogue unavailable.");
            }
            finally { _loadingPlugins = false; }
        }
    }
}
