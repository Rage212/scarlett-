using Scarlett.Services;
using Scarlett.Services.Devices;
using Scarlett.Services.Drivers;
using Scarlett.Services.Power;
using Scarlett.Services.Sleep;
using Scarlett.Services.WindowsUpdates;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Scarlett.Tests
{
    /// <summary>
    /// Every PowerShell script Scarlett runs as administrator, in each of its variants, by the source file that builds it.
    /// The tests over all of them (<see cref="ElevatedScriptDeletionTests"/>) read them here. A script that another one
    /// carries inside it (written to a file for a task to run) is listed on its own and taken out of its carrier.
    /// </summary>
    internal static class ElevatedScripts
    {
        internal sealed record Script(string Builder, string Name, string Text);

        private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
        private const string User = @"HANDHELD\player";
        private const string LegionHelper = @"C:\Program Files\Scarlett\legion-power.ps1";
        private const string Widget = "ScarlettWidget_33vtajdqryaqa";

        internal static readonly Guid Run = new("11111111-2222-3333-4444-555555555555");

        internal static IReadOnlyList<Script> All { get; } = Build().ToList();

        private static IEnumerable<Script> Build()
        {
            yield return new("ClawExScript.cs", "Claw EX session-scoped hardware bridge", ClawExScript.Text.Replace("__PIPE__", "Scarlett.ClawEX.test").Replace("__SID__", Sid).Replace("__PARENT__", "1234"));
            var slots = new (string Name, string Text)[]
            {
                ("Scarlett's widget in", ArmouryCrateScripts.SlotScript(true, true, Widget)),
                ("no widget installed", ArmouryCrateScripts.SlotScript(true, false, Widget)),
                ("the maker's widget back", ArmouryCrateScripts.SlotScript(false, true, Widget)),
                ("the slot emptied", ArmouryCrateScripts.SlotScript(false, true, Widget, makersWidget: null)),
            };
            foreach (var (name, slot) in slots)
                foreach (bool on in new[] { false, true })
                {
                    yield return new("ArmouryCrateScripts.cs", $"Armoury Crate {(on ? "on" : "off")}, {name}", ArmouryCrateScripts.ChangeScript(on, slot));
                    yield return new("LegionScripts.cs", $"Legion Space {(on ? "on" : "off")}, {name}", LegionScripts.ChangeScript(on, User, LegionHelper, "", slot, fullFanOff: on));
                }
            foreach (var (name, services, widget) in new[] { ("Armoury Crate", ArmouryCrateScripts.Services, ArmouryCrateScripts.ArmouryCrateWidget), ("Legion Space", LegionScripts.Services, (string?)null) })
            {
                string giveBack = MakerReturnScripts.ReturnScript(services, "Scarlett", Widget, widget);
                yield return new("MakerReturnScripts.cs", $"{name}'s return, set up", Without(MakerReturnScripts.AddScript(services, "Scarlett", Widget, widget), giveBack));
                yield return new("MakerReturnScripts.cs", $"{name}'s return, after an uninstall", giveBack);
            }
            yield return new("MakerReturnScripts.cs", "the return taken away", MakerReturnScripts.RemoveScript);
            foreach (var model in LegionModel.Models)
                yield return new("LegionScripts.cs", $"the helper on the {model.Name}", LegionScripts.HelperScript(new LegionScripts.HelperSettings(
                    LegionHelperProtocol.PipeName, Sid, LegionModel.MinWatts, model.MaxWatts, model.FanCurveFloor)));
            yield return new("ServiceScripts.cs", "the services' pieces", string.Join("\n",
                ServiceScripts.Setup(new[] { "DAService" }, new[] { "LegionSpace" }), ServiceScripts.Start("it did not start"), ServiceScripts.Stop, ServiceScripts.Rollback));
            yield return new("ControlSoftware.cs", "G-Helper off", GHelperScripts.Off(Sid));
            yield return new("ControlSoftware.cs", "G-Helper on", GHelperScripts.On(Sid));

            foreach (bool grant in new[] { false, true })
            {
                yield return new("PowerButtonAccess.cs", $"the set-up, power button {(grant ? "too" : "left")}", PowerButtonAccess.SetupScript(Sid, grant, run: "a1b2c3d4"));
                yield return new("PowerButtonAccess.cs", $"the handoff's part, power button {(grant ? "too" : "left")}", PowerButtonAccess.HandoffScript(Sid, grant, run: "a1b2c3d4"));
            }
            yield return new("PowerButtonAccess.cs", "the permission", PowerButtonAccess.GrantScript());
            yield return new("PowerButtonAccess.cs", "the permission taken back", PowerButtonAccess.RevokeScript());
            yield return new("FpsSetup.cs", "the frame counter's access", FpsSetup.MemberFragment(Sid) + "\n" + FpsSetup.TraceFragment(Sid));
            yield return new("GamepadRestartScript.cs", "the Ally's gamepad tasks", GamepadRestartScript.Setup(User, GamepadInterfaceIds.Ally, "A", "B", "C"));
            yield return new("GamepadRestartScript.cs", "a gamepad behind xusb22", GamepadRestartScript.Setup(User, GamepadInterfaceIds.Ally with { ThroughXusb = true, KeepInterfaces = new[] { 2 } }, "A", "B", "C"));

            yield return new("GamepadRestartScript.cs", "the gamepad tasks removed", GamepadRestartScript.Remove);

            yield return new("DriverScripts.cs", "a maker's driver", DriverInstall(@"C:\Drivers\a.exe", new string('A', 64)));
            yield return new("DriverScripts.cs", "Windows Update's driver", DriverScripts.InstallBatch(new[] { new DriverBatchItem(
                Offer(DriverSource.WindowsUpdate, null) with { Package = Offer(DriverSource.WindowsUpdate, null).Package with { UpdateId = Run.ToString() } }, null) }, Run, null)!);
            yield return new("DriverScripts.cs", "a driver put back", DriverPutBack);
            yield return new("DriverScripts.Repair.cs", "a graphics driver repaired", DriverRepair(@"C:\Drivers\a.exe", new string('A', 64), @"C:\Drivers\hold.txt"));

            yield return new("WindowsUpdateScripts.cs", "two Windows updates", WindowsUpdateScripts.Install(new[] { Run.ToString(), Guid.Empty.ToString() }, Run, @"C:\Drivers\hold.txt", 4321)!);

            const string assets = @"C:\Program Files\WindowsApps\Scarlett_1.0.0.0_x64__abc\Assets\VirtualDisplay";
            string body = PanelOffSetupScript.SetupBody(assets, User, 1920, 1080)!;
            string hash = PanelOffSetupScript.Sha256(body);
            yield return new("PanelOffSetupScript.cs", "the screen-off set-up", Without(body, PanelOffSetupScript.SwitchScript));
            yield return new("PanelOffSetupScript.cs", "the screen-off set-up's start", PanelOffSetupScript.SetupScript(@"C:\LocalState\setup.ps1", hash)!);
            yield return new("PanelOffSetupScript.cs", "the screen-off set-up riding along", PanelOffSetupScript.RideAlongScript(@"C:\LocalState\setup.ps1", hash)!);
            yield return new("PanelOffSetupScript.cs", "the screen-off removal", PanelOffSetupScript.RemoveScript());
            yield return new("PanelOffSetupScript.cs", "the screen-off switch", PanelOffSetupScript.SwitchScript);

            const string runId = "0123456789abcdef0123456789abcdef";
            var pad = new[] { @"HID\VID_0B05&PID_1B4C&MI_05&IG_00\8&2BE06C40&0&0000" };
            var shell = HidHideSetupRules.Programs(@"C:\Windows").ToArray();
            var record = new HidHideRecord(pad, shell, "1.5.230", true, true, new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc), HidHideChange.SetUp, "Scarlett", false);
            yield return new("HidHideSetupScript.cs", "the HidHide set-up", Without(HidHideSetupScript.SetUpScript(runId,
                @"C:\Program Files\WindowsApps\Scarlett\HidHide.exe", "Scarlett", HidHideSetupRules.SetUpPlan(null, pad, shell), pad, shell)!, HidHideSetupScript.CleanupScript));
            yield return new("HidHideSetupScript.cs", "the HidHide removal", Without(HidHideSetupScript.RemoveScript(runId,
                HidHideSetupRules.RemovePlan(new HidHideState(true, true, pad, shell), record), true)!, HidHideSetupScript.CleanupScript));
            yield return new("HidHideSetupScript.cs", "the HidHide clean-up at start-up", HidHideSetupScript.CleanupScript);

            yield return new("ElevatedCommand.cs", "the check before a script file runs", ElevatedCommand.Loader(@"C:\LocalState\elevated\a.ps1", new string('A', 64))!);
        }

        /// <summary>The installation of one driver from ASUS, downloaded to <paramref name="file"/>.</summary>
        internal static string DriverInstall(string file, string sha256) =>
            DriverScripts.InstallBatch(new[] { new DriverBatchItem(Offer(DriverSource.Asus, sha256), file) }, Run, null)!;

        internal const string DriverDevice = @"PCI\VEN_1002&DEV_150E\4&1";

        /// <summary>Putting a kept driver back, from a backup of a name that <see cref="ElevatedScriptRunTests"/> never makes.</summary>
        internal static string DriverPutBack => DriverScripts.RollBack("20260101-000000-ffffffff", Run)!;

        /// <summary>The graphics driver deleted and installed again from Lenovo's package, downloaded to <paramref name="file"/>.</summary>
        internal static string DriverRepair(string file, string sha256, string hold)
        {
            var offer = Offer(DriverSource.Lenovo, sha256);
            return DriverScripts.Repair(offer.Package, offer.Device, file, Run, hold)!;
        }

        private static DriverOffer Offer(DriverSource source, string? sha256) => new(
            new DriverPackage(source, DriverKind.Graphics, "AMD Graphics Driver", "32.0.1.2", null, "https://dlcdnets.asus.com/a.exe", sha256, 1, "/S", true, Array.Empty<string>()),
            new InstalledDevice(DriverDevice, "AMD Radeon", "DISPLAY", "32.0.1.1", Array.Empty<string>()));

        private static string Without(string script, string inside)
        {
            string quoted = PanelOffSetupScript.Quote(inside);
            if (!script.Contains(quoted, StringComparison.Ordinal)) throw new InvalidOperationException("The script no longer carries the other one whole; list what it carries in ElevatedScripts.");
            return script.Replace(quoted, "");
        }

        // ── Reading a script ─────────────────────────────────────────────

        /// <summary>
        /// What removes something: PowerShell's Remove-, Uninstall- and Unregister- cmdlets with the aliases, .NET's Delete calls,
        /// an entry taken out of a permission, reg delete, a mirroring robocopy, a device's or driver package's removal, and the
        /// scripts' own functions that remove (RemoveEmptyKey, Retire). A cmdlet right after a line end written as \n in the C#
        /// counts too. A variable and an event aren't anybody's to lose.
        /// </summary>
        internal static readonly Regex Removal = new(
            @"(\b|(?<=\\n))(Remove-(?!(Variable|Event)\b)|Uninstall-|Unregister-(?!Event\b)|Clear-(?=(Item|ItemProperty|Content)\b))[A-Za-z]+|(?<!function )\b(RemoveEmptyKey|Retire)\b"
            + @"|(?<![\w.$/'-])(ri|rm|rd|rp|rmdir|del|erase)(\.exe)?\s+\S"
            + @"|(\[[\w.]+\]::|\$[\w.:]+\.)(Delete\w*|RemoveAce\w*|RemoveAccessRule\w*|PurgeAccessRules)\(|\breg(\.exe)?['""]?\s+delete\b|(?<=\bpnputil(\.exe)?['""]?\s.*)[-/]d\b|'delete'|/(mir|purge)\b|'?[-/](delete-driver|remove-device)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// Each removal in a script as its whole statement (with the pipeline that feeds it), what is before it on its line, and
        /// the line; all as <see cref="Normal"/> has them. And the function it is in, or null.
        /// </summary>
        internal static IEnumerable<(string Statement, string Before, string Line, string? Function)> Removals(string script)
        {
            var inside = new Stack<(string Name, string Margin)>();
            foreach (string raw in script.Split('\n').Select(l => l.TrimEnd()))
            {
                string line = Uncommented(raw);
                var starts = Regex.Match(raw, @"^(\s*)function ([\w-]+)");
                bool oneLine = starts.Success && line.EndsWith('}');
                if (starts.Success && !oneLine) inside.Push((starts.Groups[2].Value, starts.Groups[1].Value));
                string? function = oneLine ? starts.Groups[2].Value : inside.TryPeek(out var around) ? around.Name : null;
                foreach (Match m in Removal.Matches(line))
                {
                    int start = line[..m.Index].TrimEnd().EndsWith('|') ? 0 : m.Index;
                    yield return (Normal(line[start..End(line, m.Index)]), Normal(line[..start]), Normal(line), function);
                }
                if (line == "}" && inside.TryPeek(out var ends) && raw.StartsWith(ends.Margin + "}", StringComparison.Ordinal)) inside.Pop();
            }
        }

        /// <summary>Without what doesn't change what a statement does to whom: how it takes an error, and its spacing.</summary>
        internal static string Normal(string statement) =>
            Regex.Replace(Regex.Replace(statement, @"\s-ErrorAction\s+\w+", "", RegexOptions.IgnoreCase), @"\s+", " ").Trim();

        /// <summary>A script's line without its comment.</summary>
        internal static string Uncommented(string line) => Before(line, "#");

        /// <summary>The line up to where a comment starts outside quotes, at the start or after a space.</summary>
        private static string Before(string line, string comment)
        {
            char quote = '\0';
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quote != '\0') { if (c == quote) quote = '\0'; }
                else if (c is '\'' or '"') quote = c;
                else if ((i == 0 || char.IsWhiteSpace(line[i - 1])) && string.CompareOrdinal(line, i, comment, 0, comment.Length) == 0) return line[..i].Trim();
            }
            return line.Trim();
        }

        /// <summary>The values a variable is given in a script (a foreach's list as "in …"), "parameter" for a function's own.</summary>
        internal static IEnumerable<string> ValuesOf(string script, string variable)
        {
            string[] lines = script.Split('\n').Select(Uncommented).ToArray();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                foreach (Match m in Regex.Matches(line, @"(?<!"")\$(script:|global:)?" + variable + @"\s*(\+?=(?!=)|in\b)\s*", RegexOptions.IgnoreCase))
                {
                    // To the end of the statement, which can be lines further down.
                    string value = line[(m.Index + m.Length)..];
                    int end = End(value, 0, out bool open, pipes: true);
                    for (int next = i + 1; open && next < lines.Length; next++) end = End(value += " " + lines[next], 0, out open, pipes: true);
                    yield return (m.Groups[2].Value is var how && how != "=" ? how + " " : "") + Normal(value[..end]);
                }
                if (Regex.IsMatch(line, @"^function [^{]*\([^{]*\$" + variable + @"\b[^{]*\)\s*\{", RegexOptions.IgnoreCase)) yield return "parameter";
            }
        }

        /// <summary>Where the statement at <paramref name="from"/> ends: a semicolon, a pipe or a closing bracket that isn't its own.</summary>
        private static int End(string line, int from) => End(line, from, out _);

        /// <param name="open">The line ended inside a bracket, or in a pipe that is followed, so the statement goes on.</param>
        /// <param name="pipes">Goes on past a pipe: what comes after it decides what the value is.</param>
        private static int End(string line, int from, out bool open, bool pipes = false)
        {
            open = false;
            int depth = 0;
            char quote = '\0';
            for (int i = from; i < line.Length; i++)
            {
                char c = line[i];
                if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                if (c is '\'' or '"') quote = c;
                else if (c is '(' or '{' or '[') depth++;
                else if (c is ')' or '}' or ']') { if (depth-- == 0) return i; }
                else if (depth == 0 && (c == ';' || (c == '|' && !pipes))) return i;
            }
            open = quote == '\0' && (depth > 0 || (pipes && line.TrimEnd().EndsWith('|')));
            return line.Length;
        }

        // ── The source files ─────────────────────────────────────────────

        /// <summary>The app's, the widget's and the installer's C# files with their lines, comments left out.</summary>
        internal static IEnumerable<(string Path, string[] Lines)> Sources()
        {
            string root = LayoutCatalogTests.RepoRoot();
            foreach (string folder in new[] { "Scarlett", "ScarlettWidget", "Installer" })
                foreach (string file in Directory.GetFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories))
                {
                    string path = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
                    if (path.Contains("/obj/", StringComparison.Ordinal) || path.Contains("/bin/", StringComparison.Ordinal)) continue;
                    yield return (path, File.ReadAllLines(file).Select(l => Before(l, "//")).Where(l => l.Length > 0).ToArray());
                }
        }
    }
}
