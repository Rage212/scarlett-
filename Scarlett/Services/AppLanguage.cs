using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Globalization;

namespace Scarlett.Services
{
    /// <summary>
    /// The launcher's display language: Windows' preferred languages, or one picked in Settings.
    /// Windows keeps the pick for the app, and Scarlett switches to it on its next start.
    /// </summary>
    internal static class AppLanguage
    {
        /// <summary>The language this run started with ("" follows Windows).</summary>
        internal static string Started { get; private set; } = "";

        /// <summary>The picked language tag, or "" to follow Windows.</summary>
        internal static string Override
        {
            get
            {
                try { return ApplicationLanguages.PrimaryLanguageOverride ?? ""; }
                catch (Exception ex) { DebugLogger.Log($"[Language] could not read the override: {ex.Message}"); return ""; }
            }
        }

        /// <summary>The tag in effect: the language picked in Settings, or else Windows' first choice.</summary>
        internal static string Tag
        {
            get
            {
                try { return ApplicationLanguages.Languages.FirstOrDefault() ?? "en-US"; }
                catch (Exception ex) { DebugLogger.Log($"[Language] could not read the language list: {ex.Message}"); return "en-US"; }
            }
        }

        /// <summary>The languages Scarlett ships, from its packaged resources (every Strings/&lt;tag&gt; folder).</summary>
        internal static IReadOnlyList<string> Available
        {
            get
            {
                try { return ApplicationLanguages.ManifestLanguages.ToList(); }
                catch (Exception ex) { DebugLogger.Log($"[Language] could not list languages: {ex.Message}"); return new[] { "en-US" }; }
            }
        }

        internal static bool RestartNeeded => !string.Equals(Override, Started, StringComparison.OrdinalIgnoreCase);

        /// <summary>Called once at startup, before any resource is loaded.</summary>
        internal static void Capture()
        {
            Started = Override;
            if (Started.Length > 0) DebugLogger.Log($"[Language] {Started}");
        }

        /// <summary>Pick a language tag, or "" to follow Windows. Returns false if Windows refused it.</summary>
        internal static bool Set(string tag)
        {
            try
            {
                ApplicationLanguages.PrimaryLanguageOverride = tag;
                DebugLogger.Log($"[Language] set to {(tag.Length > 0 ? tag : "Windows default")}");
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Language] could not set {tag}: {ex.Message}");
                return false;
            }
        }

        /// <summary>A language's name in that language, e.g. "English (United States)" or "中文(中国)".</summary>
        internal static string Name(string tag)
        {
            try { return new Language(tag).NativeName; }
            catch { return tag; }
        }
    }
}
