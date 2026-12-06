using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    internal static class PluginCatalogue
    {
        private const string Catalogue = "https://raw.githubusercontent.com/Rage212/scarlett-/enhanced-sleep-experimental/plugins/catalogue.json";
        private static readonly HttpClient Http = new();

        internal static OverlayPlugin? Installed(string id)
        {
            if (!SettingsStore.Data.Plugins.TryGetValue(id, out var manifest) || manifest.Length > 2048) return null;
            try
            {
                using var json = JsonDocument.Parse(manifest);
                var plugin = OverlayPlugin.Parse(json.RootElement);
                return plugin?.Id == id ? plugin : null;
            }
            catch (JsonException) { return null; }
        }

        internal static IEnumerable<OverlayPlugin> Active()
        {
            if (SettingsStore.Data.PluginSafeMode) yield break;
            foreach (string id in SettingsStore.Data.EnabledPlugins)
                if (Installed(id) is { } plugin) yield return plugin;
        }

        internal static async Task<List<OverlayPlugin>> FetchAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            using var response = await Http.GetAsync(Catalogue, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream();
            var bytes = new byte[4096];
            int length;
            while ((length = await source.ReadAsync(bytes, timeout.Token)) != 0)
            {
                if (buffer.Length + length > 65536) throw new InvalidDataException("Catalogue too large.");
                buffer.Write(bytes, 0, length);
            }
            buffer.Position = 0;
            using var document = await JsonDocument.ParseAsync(buffer, new JsonDocumentOptions { MaxDepth = 4 }, timeout.Token);
            var seen = new HashSet<string>();
            var entries = new List<OverlayPlugin>();
            foreach (var item in document.RootElement.EnumerateArray())
                if (OverlayPlugin.Parse(item) is { } plugin && seen.Add(plugin.Id)) entries.Add(plugin);
            return entries;
        }
    }
}
