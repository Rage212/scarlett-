using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Scarlett.Services
{
    /// <summary>Where the Scale shortcut Scarlett presses for Lossless Scaling came from.</summary>
    internal enum LosslessShortcutSource
    {
        /// <summary>Read from Lossless Scaling's own settings file.</summary>
        Settings,
        /// <summary>The settings file is missing, unreadable or has no shortcut: Lossless Scaling's default (Ctrl + Alt + S).</summary>
        Default,
        /// <summary>The settings name a key Scarlett can't press for it: nothing is pressed.</summary>
        Unsupported,
    }

    /// <summary>The Scale shortcut as a <see cref="KeyCombo"/> value (0 when unsupported), and its text as the file has it.</summary>
    internal sealed record LosslessShortcut(int Combo, LosslessShortcutSource Source, string? Raw = null);

    /// <summary>What Scarlett last did for a game session: the outcome of its last attempt, and how many times it pressed the shortcut.</summary>
    internal enum LosslessOutcome
    {
        None,
        /// <summary>The shortcut was pressed with the game in front.</summary>
        Asked,
        /// <summary>Lossless Scaling didn't start (or Scarlett couldn't find it).</summary>
        DidNotStart,
        /// <summary>The game wasn't in front when the shortcut was due, so nothing was pressed.</summary>
        NotInFront,
        /// <summary>Lossless Scaling's shortcut is one Scarlett can't press.</summary>
        NoShortcut,
        /// <summary>Automatic only: Lossless Scaling already seemed to be scaling the game, so pressing would have stopped it.</summary>
        AlreadyScaling,
    }

    /// <summary>Why Scarlett couldn't switch Lossless Scaling's frame generation (None: it could, or it is still switching).</summary>
    internal enum LosslessFrameGenProblem
    {
        None,
        /// <summary>Lossless Scaling didn't close (it runs as admin, or closes to the tray and couldn't be ended).</summary>
        CouldNotClose,
        /// <summary>Its settings file is missing, unreadable or not the shape Scarlett knows, or the change didn't hold.</summary>
        SettingsUnchanged,
        /// <summary>It didn't start again.</summary>
        DidNotStart,
        /// <summary>The game wasn't in front when the shortcut was due (or has no window).</summary>
        NotInFront,
        /// <summary>Its shortcut is one Scarlett can't press.</summary>
        NoShortcut,
    }

    /// <summary>
    /// The result of changing frame generation in Lossless Scaling's settings text: the new text (null when it couldn't be
    /// changed), the profile changed (its Title), whether anything changed, why not, and whether that profile also upscales.
    /// </summary>
    internal sealed record LosslessFrameGenEdit(string? Xml, string? Profile, bool Changed, string? Problem, bool Upscales);

    /// <summary>
    /// Lossless Scaling (a separate app, sold on Steam) for the in-game menu: where it installs, the shortcut its settings
    /// hold, when Scarlett asks it to scale a game by itself, and the frame generation part of its settings. Nothing here
    /// starts, presses or writes anything, so it can be tested; <see cref="LosslessScaling"/> acts on it.
    /// </summary>
    /// <remarks>
    /// Settings.xml is written by .NET's XmlSerializer: a Settings root with the app's options, and GameProfiles holding
    /// one Profile per profile (Title "Default" first; others carry a Filter: executable names, full paths or window titles,
    /// separated by ";"). Lossless Scaling keeps its settings in memory, reads the file when it starts and writes it back
    /// when it closes, so Scarlett changes the file only while it isn't running. Only frame generation (FrameGeneration,
    /// LSFG3Mode1, LSFG3Multiplier) and its own frame counter (DrawFps) are ever changed, in the profile it uses for the game.
    /// </remarks>
    internal static class LosslessScalingRules
    {
        public const string SteamAppId = "993090";
        public const string ExeName = "LosslessScaling.exe";
        public const string ProcessName = "LosslessScaling";
        /// <summary>Steam's install folder for it when its app manifest can't be read.</summary>
        public const string DefaultInstallFolder = "Lossless Scaling";

        /// <summary>Lossless Scaling's default Scale shortcut: Ctrl + Alt + S.</summary>
        public static readonly int DefaultCombo = KeyCombo.Pack(0x53, ctrl: true, alt: true);

        /// <summary>
        /// Where LosslessScaling.exe would be in each Steam library: in the folder its app manifest names, then in Steam's
        /// usual folder name, without repeats.
        /// </summary>
        /// <param name="libraries">Each library's "steamapps" folder, with the install folder its manifest for the app names (null: no manifest there).</param>
        public static IReadOnlyList<string> ExeCandidates(IEnumerable<(string SteamApps, string? InstallDir)> libraries)
        {
            var paths = new List<string>();
            void Add(string path)
            {
                if (!paths.Contains(path, StringComparer.OrdinalIgnoreCase)) paths.Add(path);
            }
            var all = libraries.ToList();
            foreach (var (apps, dir) in all)
                if (!string.IsNullOrWhiteSpace(dir) && dir.IndexOfAny(Path.GetInvalidPathChars()) < 0)
                    Add(Path.Combine(apps, "common", dir.Trim(), ExeName));
            foreach (var (apps, _) in all)
                Add(Path.Combine(apps, "common", DefaultInstallFolder, ExeName));
            return paths;
        }

        /// <summary>
        /// The Scale shortcut from the text of Lossless Scaling's Settings.xml (null: there is no file). Its root element is
        /// Settings, with Hotkey naming the key (as .NET's WPF names keys: "S", "D1", "F5") and HotkeyModifierKeys the
        /// modifiers, space separated ("Alt Control"). Anything unreadable falls back to the app's own default.
        /// </summary>
        public static LosslessShortcut ShortcutFrom(string? settingsXml)
        {
            if (string.IsNullOrWhiteSpace(settingsXml)) return new(DefaultCombo, LosslessShortcutSource.Default);
            XElement? root;
            try { root = XDocument.Parse(settingsXml).Root; }
            catch (System.Xml.XmlException) { return new(DefaultCombo, LosslessShortcutSource.Default); }
            string? key = Child(root, "Hotkey");
            if (string.IsNullOrWhiteSpace(key)) return new(DefaultCombo, LosslessShortcutSource.Default);
            string? modifiers = Child(root, "HotkeyModifierKeys");
            string raw = string.IsNullOrWhiteSpace(modifiers) ? key.Trim() : $"{modifiers.Trim()} + {key.Trim()}";
            return ParseShortcut(key, modifiers) is int combo
                ? new LosslessShortcut(combo, LosslessShortcutSource.Settings, raw)
                : new LosslessShortcut(0, LosslessShortcutSource.Unsupported, raw);
        }

        /// <summary>Whether the settings say Lossless Scaling starts with admin rights (it then asks Windows each time it starts).</summary>
        public static bool StartsAsAdmin(string? settingsXml)
        {
            if (string.IsNullOrWhiteSpace(settingsXml)) return false;
            try { return string.Equals(Child(XDocument.Parse(settingsXml).Root, "StartAsAdmin")?.Trim(), "true", StringComparison.OrdinalIgnoreCase); }
            catch (System.Xml.XmlException) { return false; }
        }

        /// <summary>A direct child's text, matched by local name so a namespace on the file can't hide it.</summary>
        private static string? Child(XElement? parent, string name) =>
            parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;

        /// <summary>
        /// A key and its modifiers as a <see cref="KeyCombo"/> value, or null when Scarlett can't press it: a key it doesn't
        /// know, a modifier key on its own, or a modifier name it doesn't know.
        /// </summary>
        public static int? ParseShortcut(string? key, string? modifiers)
        {
            if (VirtualKey(key) is not int vk) return null;
            int flags = 0;
            foreach (var part in (modifiers ?? "").Split(new[] { ' ', ',', '+', '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                switch (part.ToLowerInvariant())
                {
                    case "none": break;
                    case "control" or "ctrl": flags |= KeyCombo.Ctrl; break;
                    case "alt": flags |= KeyCombo.Alt; break;
                    case "shift": flags |= KeyCombo.Shift; break;
                    case "windows" or "win": flags |= KeyCombo.Win; break;
                    default: return null;
                }
            }
            return KeyCombo.Pack(vk, flags);
        }

        private static readonly Dictionary<string, int> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Space"] = 0x20, ["Tab"] = 0x09, ["Return"] = 0x0D, ["Enter"] = 0x0D, ["Escape"] = 0x1B, ["Back"] = 0x08,
            ["Insert"] = 0x2D, ["Delete"] = 0x2E, ["Home"] = 0x24, ["End"] = 0x23,
            ["PageUp"] = 0x21, ["Prior"] = 0x21, ["PageDown"] = 0x22, ["Next"] = 0x22,
            ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28,
            ["Multiply"] = 0x6A, ["Add"] = 0x6B, ["Subtract"] = 0x6D, ["Decimal"] = 0x6E, ["Divide"] = 0x6F,
            ["Pause"] = 0x13, ["Scroll"] = 0x91, ["PrintScreen"] = 0x2C, ["Snapshot"] = 0x2C,
            ["OemTilde"] = 0xC0, ["Oem3"] = 0xC0,
        };

        /// <summary>The virtual-key code for a WPF key name ("S", "D1", "NumPad2", "F5", "Home"), or null.</summary>
        public static int? VirtualKey(string? name)
        {
            var n = name?.Trim();
            if (string.IsNullOrEmpty(n)) return null;
            if (n.Length == 1 && char.IsAsciiLetter(n[0])) return char.ToUpperInvariant(n[0]);
            if (n.Length == 1 && char.IsAsciiDigit(n[0])) return n[0];
            if (n.Length == 2 && (n[0] is 'D' or 'd') && char.IsAsciiDigit(n[1])) return n[1];
            if (n.Length == 7 && n.StartsWith("NumPad", StringComparison.OrdinalIgnoreCase) && char.IsAsciiDigit(n[6])) return 0x60 + (n[6] - '0');
            if (n.Length is 2 or 3 && (n[0] is 'F' or 'f') && int.TryParse(n.AsSpan(1), out int f) && f is >= 1 and <= 24) return 0x70 + f - 1;
            return NamedKeys.TryGetValue(n, out int vk) ? vk : null;
        }

        // ── Scaling a game by itself ────────────────────────────────────

        /// <summary>
        /// How long the game's window has to stay in front before Scarlett presses the shortcut for it: past splash screens
        /// and the first resolution change, which can replace the window.
        /// </summary>
        public static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(8);

        /// <summary>One game session: the game and the process its window belongs to.</summary>
        public static string SessionKey(string gameKey, int processId) => $"{gameKey}|{processId}";

        // Programs in a game's folder that come before the game and have their own windows.
        private static readonly string[] NotTheGame = { "launcher", "bootstrap", "crashhandler", "crashreport", "setup", "prereq", "redist" };

        /// <summary>A launcher, crash reporter or installer in the game's folder, by its program's name: never scaled by itself.</summary>
        public static bool LooksLikeLauncher(string? programPath)
        {
            if (string.IsNullOrWhiteSpace(programPath)) return false;
            string name = Path.GetFileNameWithoutExtension(programPath).Replace("_", "").Replace("-", "").Replace(" ", "");
            return NotTheGame.Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The window is at least half its display's width and height: a game, windowed smaller than the screen for
        /// Lossless Scaling to upscale, or full screen; not a small launcher or dialog.
        /// </summary>
        public static bool BigEnough(ScreenBox window, ScreenBox display) =>
            display.Width > 0 && display.Height > 0 && window.Width * 2 >= display.Width && window.Height * 2 >= display.Height;

        /// <summary>Whether Scarlett presses the shortcut for the game in front now, by itself.</summary>
        /// <param name="wanted">The player turned on "Scale when this game starts" for it.</param>
        /// <param name="handledThisSession">Scarlett already pressed (or decided not to) for this session; the shortcut turns scaling on and off, so it is pressed once.</param>
        /// <param name="inFrontFor">How long this window has been in front without the in-game menu over it.</param>
        public static bool AutoScaleDue(bool wanted, bool handledThisSession, TimeSpan inFrontFor, bool minimized, bool bigEnough, bool launcher) =>
            wanted && !handledThisSession && !minimized && bigEnough && !launcher && inFrontFor >= SettleTime;

        /// <summary>
        /// A Lossless Scaling window that looks like its scaled output: shown, not minimized, always on top and covering
        /// the game's whole display. A guess from the outside (Lossless Scaling doesn't say whether it is scaling): used
        /// only to avoid pressing the shortcut by itself when that would stop scaling, and in the log.
        /// </summary>
        public static bool LooksLikeScalingOutput(bool visible, bool minimized, bool topmost, ScreenBox window, ScreenBox display)
        {
            if (!visible || minimized || !topmost || display.Width <= 0 || display.Height <= 0) return false;
            long left = Math.Max(window.X, display.X), top = Math.Max(window.Y, display.Y);
            long right = Math.Min((long)window.X + window.Width, (long)display.X + display.Width);
            long bottom = Math.Min((long)window.Y + window.Height, (long)display.Y + display.Height);
            if (right <= left || bottom <= top) return false;
            return (right - left) * (bottom - top) * 100 >= (long)display.Width * display.Height * 95;
        }

        /// <summary>
        /// After Scarlett's latest press in a session: true when it asked to scale, false when to stop. The shortcut
        /// switches scaling on and off, and Lossless Scaling starts out not scaling, so odd presses ask to scale.
        /// </summary>
        public static bool AskedToScale(int presses) => presses % 2 == 1;

        // ── Frame generation (its settings file) ────────────────────────

        /// <summary>The frame generation choices Scarlett offers: off, then LSFG 3 at a fixed 2×, 3× and 4×.</summary>
        public static readonly int[] FrameGenChoices = { 0, 2, 3, 4 };

        /// <summary>Settings.xml's values: FrameGeneration off or LSFG 3, and LSFG 3's fixed-multiplier mode.</summary>
        public const string FrameGenOff = "Off", FrameGenLsfg3 = "LSFG3", Lsfg3Fixed = "FIXED";

        /// <summary>
        /// How long Scarlett waits after the last change before it applies one: each change restarts Lossless Scaling, so
        /// pressing three times to go from off to 4× restarts it once.
        /// </summary>
        public static readonly TimeSpan FrameGenSettle = TimeSpan.FromMilliseconds(700);

        /// <summary>One of <see cref="FrameGenChoices"/> from any number: below 2 is off, above 4 is 4×.</summary>
        public static int FrameGenChoice(int multiplier) => multiplier < 2 ? 0 : Math.Min(multiplier, 4);

        /// <summary>The tile's A press: Off goes to 2×; any multiplier goes off (3× and 4× are chosen directly).</summary>
        public static int ToggledFrameGen(int current) => current > 0 ? 0 : 2;

        /// <summary>The next choice for ‹ › (Off, 2×, 3×, 4×), stopping at the ends.</summary>
        public static int SteppedFrameGen(int current, int dir)
        {
            int i = Array.IndexOf(FrameGenChoices, FrameGenChoice(current));
            return FrameGenChoices[Math.Clamp(i + Math.Sign(dir), 0, FrameGenChoices.Length - 1)];
        }

        // The Profile elements in the order Lossless Scaling 3.2 writes them: one that is missing is added after the
        // nearest one before it that is there (else before the nearest one after it, else at the end).
        private static readonly string[] ProfileOrder =
        {
            "Title", "Filter", "AutoScale", "AutoScaleDelay", "ScalingMode", "ScalingFitMode", "ScaleFactor", "ResizeBeforeScaling", "WindowedMode",
            "ScalingType", "FSRType", "LS1Type", "LSFG2Mode", "LSFG3Mode1", "LSFG3Multiplier", "LSFG3Target", "LSFGFlowScale", "LSFGSize",
            "Anime4kType", "Sharpness", "LS1Sharpness", "VRS", "FrameGeneration", "ClipCursor", "AdjustCursorSpeed", "HideCursor", "ScaleCursor",
            "SyncMode", "MaxFrameLatency", "GsyncSupport", "HdrSupport", "DrawFps", "CaptureApi", "QueueTarget", "PreferredGpuId", "OutputDisplayId",
            "CropInput", "CropInputLeft", "CropInputTop", "CropInputRight", "CropInputBottom", "MultiDisplayMode",
        };

        /// <summary>A direct child, matched by local name.</summary>
        private static XElement? Element(XElement? parent, string name) =>
            parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name);

        /// <summary>A program's file name from a Windows path (on any system the tests run on).</summary>
        private static string? FileName(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var p = path.Trim();
            return p.Substring(p.LastIndexOfAny(new[] { '\\', '/' }) + 1);
        }

        /// <summary>
        /// The profile Lossless Scaling uses for a game: the first whose Filter (entries separated by ";") names the game's
        /// program, by file name or full path, or its window title; else the one titled Default; else the first.
        /// </summary>
        private static XElement? ProfileFor(XElement? root, string? exePath, string? windowTitle)
        {
            var profiles = Element(root, "GameProfiles")?.Elements().Where(e => e.Name.LocalName == "Profile").ToList();
            if (profiles == null || profiles.Count == 0) return null;
            string? exeName = FileName(exePath);
            bool Same(string entry, string? what) => !string.IsNullOrWhiteSpace(what) && string.Equals(entry, what.Trim(), StringComparison.OrdinalIgnoreCase);
            foreach (var p in profiles)
            {
                var filter = Element(p, "Filter")?.Value;
                if (string.IsNullOrWhiteSpace(filter)) continue;
                foreach (var entry in filter.Split(';').Select(x => x.Trim()).Where(x => x.Length > 0))
                    if (Same(entry, exeName) || Same(entry, exePath) || Same(entry, windowTitle)) return p;
            }
            return profiles.FirstOrDefault(p => string.Equals(Element(p, "Title")?.Value.Trim(), "Default", StringComparison.OrdinalIgnoreCase)) ?? profiles[0];
        }

        private static XDocument? ParseSettings(string? settingsXml)
        {
            if (string.IsNullOrWhiteSpace(settingsXml)) return null;
            try
            {
                var doc = XDocument.Parse(settingsXml, LoadOptions.PreserveWhitespace);
                return doc.Root?.Name.LocalName == "Settings" ? doc : null;
            }
            catch (System.Xml.XmlException) { return null; }
        }

        /// <summary>Whether Scarlett can change frame generation in this settings text: it reads as Lossless Scaling's and has a profile.</summary>
        public static bool CanEditFrameGeneration(string? settingsXml) => ProfileFor(ParseSettings(settingsXml)?.Root, null, null) != null;

        /// <summary>
        /// What the profile Lossless Scaling uses for a game holds: the frame generation multiplier (0: off; null: the file
        /// can't tell, or it is set to something Scarlett doesn't offer, such as LSFG 2 or adaptive), whether its own
        /// frame counter is on, and the profile's title.
        /// </summary>
        public static (int? Multiplier, bool? DrawFps, string? Profile) FrameGenerationIn(string? settingsXml, string? exePath, string? windowTitle)
        {
            var profile = ProfileFor(ParseSettings(settingsXml)?.Root, exePath, windowTitle);
            if (profile == null) return (null, null, null);
            string? Value(string name) => Element(profile, name)?.Value.Trim();
            bool? drawFps = bool.TryParse(Value("DrawFps"), out var d) ? d : null;
            string title = Value("Title") ?? "";
            string? fg = Value("FrameGeneration");
            if (string.Equals(fg, FrameGenOff, StringComparison.OrdinalIgnoreCase)) return (0, drawFps, title);
            if (!string.Equals(fg, FrameGenLsfg3, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Value("LSFG3Mode1"), Lsfg3Fixed, StringComparison.OrdinalIgnoreCase)
                || !int.TryParse(Value("LSFG3Multiplier"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int x))
                return (null, drawFps, title);
            return (x, drawFps, title);
        }

        /// <summary>
        /// Lossless Scaling's settings text with frame generation set for a game, in the profile it uses for the game (see
        /// <see cref="ProfileFor"/>). N×: FrameGeneration LSFG3, LSFG3Mode1 FIXED, LSFG3Multiplier N and DrawFps false
        /// (Scarlett's overlay shows the frame rates instead). Off: FrameGeneration Off, the rest left as it is. Nothing
        /// else changes: other elements, their order, unknown ones, the declaration, indentation and line endings stay.
        /// A missing element is added beside its neighbours. Text that isn't Lossless Scaling's settings is never changed.
        /// </summary>
        public static LosslessFrameGenEdit WithFrameGeneration(string? settingsXml, string? exePath, string? windowTitle, int multiplier)
        {
            static LosslessFrameGenEdit Fail(string why) => new(null, null, false, why, false);
            multiplier = FrameGenChoice(multiplier);
            if (string.IsNullOrWhiteSpace(settingsXml)) return Fail("there is no settings file");
            XDocument doc;
            try { doc = XDocument.Parse(settingsXml, LoadOptions.PreserveWhitespace); }
            catch (System.Xml.XmlException ex) { return Fail("it isn't readable: " + ex.Message); }
            var root = doc.Root;
            if (root == null || root.Name.LocalName != "Settings") return Fail("it isn't Lossless Scaling's settings");
            var profile = ProfileFor(root, exePath, windowTitle);
            if (profile == null) return Fail("it has no profiles");
            string title = Element(profile, "Title")?.Value.Trim() ?? "";
            bool upscales = !string.Equals(Element(profile, "ScalingType")?.Value.Trim() ?? FrameGenOff, FrameGenOff, StringComparison.OrdinalIgnoreCase);

            var changes = multiplier == 0
                ? new[] { ("FrameGeneration", FrameGenOff) }
                : new[]
                {
                    ("FrameGeneration", FrameGenLsfg3), ("LSFG3Mode1", Lsfg3Fixed),
                    ("LSFG3Multiplier", multiplier.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("DrawFps", "false"),
                };
            foreach (var (name, _) in changes)
                if (Element(profile, name) is { HasElements: true }) return Fail($"its {name} isn't a plain value");
            bool changed = false;
            foreach (var (name, value) in changes)
            {
                var e = Element(profile, name);
                if (e == null) { Insert(profile, name, value); changed = true; }
                else if (e.Value != value) { e.Value = value; changed = true; }
            }
            if (!changed) return new LosslessFrameGenEdit(settingsXml, title, false, null, upscales);
            var text = Serialize(settingsXml, root);
            return text == null ? Fail("its layout isn't one Scarlett can keep") : new LosslessFrameGenEdit(text, title, true, null, upscales);
        }

        /// <summary>Add a missing element to a profile next to its neighbours, indented as they are.</summary>
        private static void Insert(XElement profile, string name, string value)
        {
            var element = new XElement(profile.Name.Namespace + name, value);
            int at = Array.IndexOf(ProfileOrder, name);
            XElement? Present(int i) => i >= 0 && i < ProfileOrder.Length ? Element(profile, ProfileOrder[i]) : null;
            // The indentation the profile's children have: the whitespace before its first child element.
            string? indent = (profile.Elements().FirstOrDefault()?.PreviousNode as XText)?.Value;
            for (int i = at - 1; i >= 0; i--)
                if (Present(i) is { } before)
                {
                    if (indent != null) before.AddAfterSelf(new XText(indent), element);
                    else before.AddAfterSelf(element);
                    return;
                }
            for (int i = at + 1; at >= 0 && i < ProfileOrder.Length; i++)
                if (Present(i) is { } after)
                {
                    if (indent != null) after.AddBeforeSelf(element, new XText(indent));
                    else after.AddBeforeSelf(element);
                    return;
                }
            var last = profile.Elements().LastOrDefault();
            if (last != null && indent != null) last.AddAfterSelf(new XText(indent), element);
            else if (last != null) last.AddAfterSelf(element);
            else profile.Add(element);
        }

        /// <summary>
        /// The changed root put back between the original text's prologue (declaration, comments) and whatever followed
        /// the root, with the original's line endings. Null when the root's place in the text can't be found.
        /// </summary>
        private static string? Serialize(string original, XElement root)
        {
            int start = RootStart(original);
            string close = "</" + root.Name.LocalName;
            int closeAt = original.LastIndexOf(close, StringComparison.Ordinal);
            int end = closeAt < 0 ? -1 : original.IndexOf('>', closeAt);
            if (start < 0 || end < 0 || end < start) return null;
            string body = root.ToString(SaveOptions.DisableFormatting).Replace("\r\n", "\n");
            if (original.Contains("\r\n", StringComparison.Ordinal)) body = body.Replace("\n", "\r\n");
            return original.Substring(0, start) + body + original.Substring(end + 1);
        }

        /// <summary>Where the root element's start tag is: the first "&lt;" that isn't the declaration, a comment, a processing instruction or a DOCTYPE.</summary>
        private static int RootStart(string text)
        {
            int i = 0;
            while ((i = text.IndexOf('<', i)) >= 0)
            {
                if (string.CompareOrdinal(text, i, "<!--", 0, 4) == 0)
                {
                    int e = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    if (e < 0) return -1;
                    i = e + 3;
                }
                else if (i + 1 < text.Length && (text[i + 1] == '?' || text[i + 1] == '!'))
                {
                    int e = text.IndexOf('>', i + 2);
                    if (e < 0) return -1;
                    i = e + 1;
                }
                else return i;
            }
            return -1;
        }
    }
}
