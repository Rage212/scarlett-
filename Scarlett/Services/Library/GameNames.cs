using Scarlett.Models;
using System.Collections.Generic;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Names you gave games. Kept in settings by game key and applied to every scan, so a library refresh doesn't undo them.
    /// The store's name is kept in <see cref="Game.StoreName"/> for Reset to default and for matching store data.
    /// </summary>
    public static class GameNames
    {
        /// <summary>Show the custom name if there is one, otherwise the store's. Safe to call more than once.</summary>
        public static void Apply(Game g) => Apply(g, GameDisplayName.Code(), null);

        public static void Apply(IEnumerable<Game> games)
        {
            var code = GameDisplayName.Code();
            var apps = code == null ? null : GameDisplayName.Apps(); // once for the whole library, not per game
            foreach (var g in games) Apply(g, code, apps);
        }

        private static void Apply(Game g, string? code, IReadOnlyDictionary<string, SteamAppInfo.App>? apps)
        {
            var store = g.StoreName ?? g.Name;
            if (SettingsStore.Data.GameNames.TryGetValue(g.Key, out var custom) && !string.IsNullOrWhiteSpace(custom))
            {
                g.StoreName = store;
                g.Name = custom;
                return;
            }
            var display = GameDisplayName.Of(g, store, code, apps);
            g.Name = display;
            g.StoreName = display == store ? null : store;
        }

        public static bool IsRenamed(Game g) => SettingsStore.Data.GameNames.ContainsKey(g.Key);

        /// <summary>Rename (or with null / blank / the store's own name, go back to the default name).</summary>
        public static void Set(Game g, string? name)
        {
            name = name?.Trim();
            if (string.IsNullOrEmpty(name) || name == (g.StoreName ?? g.Name) || name == g.Name)
                SettingsStore.Data.GameNames.Remove(g.Key);
            else
                SettingsStore.Data.GameNames[g.Key] = name;
            SettingsStore.Save();
            Apply(g);
        }
    }
}
