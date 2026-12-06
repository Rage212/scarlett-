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
                new() { Label = "Import declarative plugin file", Detail = "Import an API 1 JSON manifest. No executable code is accepted.", Invoke = ImportLocalOverlayPlugin },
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
            if (plugin != null)
                rows.Add(new PadRow
                {
                    Label = "Pinned tab order",
                    Value = () =>
                    {
                        int at = settings.PinnedOverlayPlugins.IndexOf(id);
                        return at >= 0 ? (at + 1).ToString() : "Unpinned";
                    },
                    Adjust = direction =>
                    {
                        var pins = settings.PinnedOverlayPlugins;
                        int at = pins.IndexOf(id);
                        int next = at + direction;
                        if (at < 0 || next < 0 || next >= pins.Count) return;
                        (pins[at], pins[next]) = (pins[next], pins[at]);
                        SettingsStore.Save();
                    },
                });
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

        private void OpenCataloguePlugin(OverlayPlugin plugin, Action refreshCatalogue)
        {
            var old = PluginCatalogue.Installed(plugin.Id);
            bool canInstall = old == null || old.Version < plugin.Version;
            string action = old == null ? "Install" : "Update";
            var panel = new PadPanel(PanelSide.Full, "Plugin catalogue", plugin.Name, settingsRows: true);
            panel.List.SetRows(new[]
            {
                new PadRow { Label = plugin.Category, Detail = plugin.Description, Enabled = false },
                new PadRow { Label = "Catalogue version", Value = () => plugin.Version.ToString() },
                new PadRow { Label = "Installed version", Value = () => old?.Version.ToString() ?? "None" },
                new PadRow { Label = "Permission", Value = () => plugin.Permission },
                new PadRow
                {
                    Label = action, Enabled = canInstall,
                    Invoke = () => Confirm(PanelSide.Full,
                        $"{action} {plugin.Name} {plugin.Version}? Permission: {plugin.Permission}. It will be disabled until you enable it.", action, () =>
                        {
                            SettingsStore.Data.Plugins[plugin.Id] = plugin.Json;
                            SettingsStore.Data.EnabledPlugins.Remove(plugin.Id);
                            SettingsStore.Save();
                            RefreshPlugins();
                            panel.Back?.Invoke();
                            refreshCatalogue();
                        }),
                },
            }, canInstall ? 4 : 1);
            PushSettingsPage(panel, plugin.Name);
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
                string? query = null;
                void Fill()
                {
                    var rows = new List<PadRow>
                    {
                        new() { Label = "Search plugins", Value = () => query ?? "All plugins", Invoke = () =>
                            EditText("Search plugins", "Name, description or category", query, value =>
                            {
                                query = value;
                                Fill();
                            }) },
                    };
                    var matches = entries.Where(plugin => plugin.Matches(query ?? ""))
                        .OrderBy(plugin => plugin.Category).ThenBy(plugin => plugin.Name, StringComparer.CurrentCultureIgnoreCase);
                    foreach (var category in matches.GroupBy(plugin => plugin.Category))
                    {
                        rows.Add(PadRow.Section(category.Key));
                        foreach (var plugin in category)
                        {
                            var old = PluginCatalogue.Installed(plugin.Id);
                            bool install = old == null || old.Version < plugin.Version;
                            rows.Add(new PadRow
                            {
                                Label = plugin.Name, Value = () => install ? (old == null ? "Install" : "Update") : "Installed",
                                Detail = $"Version {plugin.Version} · permission: {plugin.Permission}. {plugin.Description}",
                                OpensPage = true,
                                Invoke = () => OpenCataloguePlugin(plugin, Fill),
                            });
                        }
                    }
                    if (rows.Count == 1) rows.Add(new PadRow { Label = "No matching plugins", Enabled = false });
                    panel.List.SetRows(rows);
                }
                Fill();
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
