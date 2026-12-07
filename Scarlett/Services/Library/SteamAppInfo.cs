using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Names and types of Steam apps from Steam's own cache, <c>appcache\appinfo.vdf</c>: everything the client knows about
    /// the apps in your library, kept on the PC, so naming uninstalled games needs no network or API key.
    /// </summary>
    /// <remarks>
    /// Binary format: a header (magic, universe; version 29 adds the offset of a string table), then one entry per app
    /// (app id, size, state, update time, PICS token, two SHA-1s, change number) followed by its binary KeyValues, and an
    /// app id of 0 at the end. Version 29 writes key names as indexes into the string table instead of inline text.
    /// </remarks>
    internal static class SteamAppInfo
    {
        private const uint V27 = 0x07564427, V28 = 0x07564428, V29 = 0x07564429;

        public sealed record App(string Name, string? Type, IReadOnlyDictionary<string, string>? LocalizedNames = null)
        {
            /// <summary>Steam calls it a game. Software ("Application"), tools, DLC, soundtracks and videos aren't.</summary>
            public bool IsGame => Type == null || Type.Equals("game", StringComparison.OrdinalIgnoreCase);
            public bool IsSoftware => Type != null && Type.Equals("application", StringComparison.OrdinalIgnoreCase);
        }

        private static (DateTime Written, Dictionary<string, App> Apps)? _all;
        private static readonly object Gate = new();

        /// <summary>Every app in the file, read once per change of the file (both library scans use it).</summary>
        public static Dictionary<string, App> All(string steamPath)
        {
            var file = Path.Combine(steamPath, "appcache", "appinfo.vdf");
            var written = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : default;
            lock (Gate)
            {
                if (_all is { } cached && cached.Written == written) return cached.Apps;
                var apps = Read(steamPath, null);
                _all = (written, apps);
                return apps;
            }
        }

        /// <summary>Name and type of each wanted app found in the file (all apps when <paramref name="wanted"/> is null).</summary>
        public static Dictionary<string, App> Read(string steamPath, ICollection<string>? wanted)
        {
            var result = new Dictionary<string, App>();
            var file = Path.Combine(steamPath, "appcache", "appinfo.vdf");
            if (!File.Exists(file)) return result;
            try
            {
                var b = File.ReadAllBytes(file);
                int i = 0;
                uint magic = U32(b, ref i);
                if (magic is not (V27 or V28 or V29)) { DebugLogger.Log($"[Steam] appinfo.vdf: unknown version 0x{magic:X8}"); return result; }
                i += 4; // universe
                string[]? strings = null;
                if (magic == V29)
                {
                    long table = BitConverter.ToInt64(b, i);
                    i += 8;
                    strings = StringTable(b, (int)table);
                }
                int header = magic == V27 ? 40 : 60; // after the size field: state, update time, token, SHA-1 (+ binary SHA-1)
                while (i + 8 <= b.Length)
                {
                    uint appId = U32(b, ref i);
                    if (appId == 0) break;
                    int size = (int)U32(b, ref i);
                    int next = i + size;
                    var id = appId.ToString();
                    if (wanted == null || wanted.Contains(id))
                    {
                        int k = i + header;
                        var root = Node(b, ref k, strings, next);
                        var common = (root.GetValueOrDefault("appinfo") as Dictionary<string, object>)?.GetValueOrDefault("common") as Dictionary<string, object>;
                        if (common?.GetValueOrDefault("name") is string name && name.Length > 0)
                            result[id] = new App(name, common.GetValueOrDefault("type") as string, Localized(common));
                    }
                    i = next;
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Steam] appinfo.vdf unreadable: {ex.Message}"); }
            return result;
        }

        /// <summary>The names Steam keeps per language ("schinese", "japanese", …), or null when the app has none.</summary>
        private static IReadOnlyDictionary<string, string>? Localized(Dictionary<string, object> common)
        {
            if (common.GetValueOrDefault("name_localized") is not Dictionary<string, object> raw) return null;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (language, value) in raw)
                if (value is string text && text.Length > 0) map[language] = text;
            return map.Count > 0 ? map : null;
        }

        private static uint U32(byte[] b, ref int i) { uint v = BitConverter.ToUInt32(b, i); i += 4; return v; }

        private static string[] StringTable(byte[] b, int at)
        {
            int count = (int)BitConverter.ToUInt32(b, at);
            int i = at + 4;
            var list = new string[count];
            for (int n = 0; n < count; n++) list[n] = Text(b, ref i);
            return list;
        }

        private static Dictionary<string, object> Node(byte[] b, ref int i, string[]? strings, int end)
        {
            var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            while (i < end)
            {
                byte type = b[i++];
                if (type is 8 or 11) return d;
                string key = strings != null ? strings[BitConverter.ToInt32(b, (i += 4) - 4)] : Text(b, ref i);
                object value = type switch
                {
                    0 => Node(b, ref i, strings, end),
                    1 => Text(b, ref i),
                    2 or 4 or 6 => BitConverter.ToInt32(b, (i += 4) - 4),
                    3 => BitConverter.ToSingle(b, (i += 4) - 4),
                    5 => WideText(b, ref i),
                    7 or 10 => BitConverter.ToInt64(b, (i += 8) - 8),
                    _ => throw new InvalidDataException($"unknown value type {type} at {i}"),
                };
                d[key] = value;
            }
            return d;
        }

        private static string Text(byte[] b, ref int i)
        {
            int end = Array.IndexOf(b, (byte)0, i);
            if (end < 0) throw new InvalidDataException("unterminated string");
            var s = Encoding.UTF8.GetString(b, i, end - i);
            i = end + 1;
            return s;
        }

        private static string WideText(byte[] b, ref int i)
        {
            int start = i;
            while (i + 1 < b.Length && (b[i] != 0 || b[i + 1] != 0)) i += 2;
            var s = Encoding.Unicode.GetString(b, start, i - start);
            i += 2;
            return s;
        }
    }
}
