using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Performance: who controls performance and the apps kept running beside it, the normal settings (power
    /// per source with its way, the frame rate limit, power levels, CPU boost, fan mode, charge limit), the games with a
    /// preset (PerformanceSettingsRows.Presets), video memory, the AMD driver's graphics options (where the driver offers
    /// any), and Lossless Scaling. Its rows follow the control apps that start or stop while Settings is open, and the
    /// presets changed meanwhile.
    /// </summary>
    internal sealed partial class PerformanceSettingsRows : SettingsRowsBase
    {
        /// <summary>The control apps the Performance control rows were built with (choices and keep rows, by id), to tell when they changed.</summary>
        private string? _controlChoicesShown;

        /// <summary>The control switch: the Performance control row starts it, and its rows wait while one runs.</summary>
        private readonly ControlSwitchFlow _controlSwitch;

        /// <summary>≡ Options' panels: the Game preset editor and its pickers, which the Game presets rows open.</summary>
        private readonly GameOptionsPanels _gameOptions;

        public PerformanceSettingsRows(SettingsRowsContext context, ControlSwitchFlow controlSwitch, GameOptionsPanels gameOptions) : base(context)
        {
            _controlSwitch = controlSwitch;
            _gameOptions = gameOptions;
        }

        public override void Register()
        {
            AddCategory(SettingsViewModel.PerformanceId, rail: 100, hub: 500,
                () => new(L10n.Get("PerformanceSection"), "\uE945", PerformanceSummary));
            AddRows("performance.control", SettingsViewModel.PerformanceId, 0, PerformanceControlRows);
            AddRows("performance.clawNative", SettingsViewModel.PerformanceId, 10, ClawNativeRows);
            AddRows("performance.power", SettingsViewModel.PerformanceId, 100, PerformancePowerRows);
            AddRows("performance.launching", SettingsViewModel.PerformanceId, 120, LaunchingRows);
            AddRows("performance.presets", SettingsViewModel.PerformanceId, 150, GamePresetRows);
            AddRows("performance.videoMemory", SettingsViewModel.PerformanceId, 200, VideoMemoryRows);
            AddRows("performance.graphics", SettingsViewModel.PerformanceId, 300, GraphicsSettingsRows);
            AddRows("performance.intel", SettingsViewModel.PerformanceId, 310, IntelGraphicsRows);
            AddRows("performance.frameLimiter", SettingsViewModel.PerformanceId, 350, FrameLimiterRows);
            AddRows("performance.losslessScaling", SettingsViewModel.PerformanceId, 400, LosslessScalingSettingsRows);
            // Settings closes before a live rebuild tears the page down; this covers it if it didn't.
            Host.Lifetime.Defer(SettingsClosed, "PowerService.ControlStatusChanged");
        }

        /// <summary>
        /// Settings opened: control apps that start or stop while it is open show in the Performance control row, and
        /// presets changed while it is open (in their editor, or by a game starting) in the Game presets rows.
        /// </summary>
        public void SettingsOpened()
        {
            PowerService.ControlStatusChanged -= OnControlStatusChanged;
            PowerService.ControlStatusChanged += OnControlStatusChanged;
            WatchPresets(true);
        }

        /// <summary>Settings closed: control apps starting or stopping, and presets changing, no longer concern its rows.</summary>
        public void SettingsClosed()
        {
            PowerService.ControlStatusChanged -= OnControlStatusChanged;
            WatchPresets(false);
        }

        /// <summary>
        /// While Settings is open: a control app started or stopped. Its rows follow without moving the focus: the values
        /// and notes are read again, or the rows are built again when the Performance control list itself changed. Left
        /// alone while a switch runs (its window is up, and Settings is built again when it ends).
        /// </summary>
        private void OnControlStatusChanged()
        {
            if (_controlSwitch.Running || Settings.Active is not { } settings) return;
            if (_controlChoicesShown != null && _controlChoicesShown != ControlSwitchFlow.ControlChoicesKey()) settings.Rebuild();
            else settings.Refresh();
        }

        /// <summary>On a living-room PC the Performance control row only stays while Scarlett still holds an Ally's power, so it can be handed back.</summary>
        private static bool ShowDeviceControl() => PowerService.Backend != null && (!DeviceProfile.IsLivingRoom || PowerService.ScarlettControl);

        /// <summary>Performance control and, under it, the apps kept running beside it (performance.control).</summary>
        private PadRow[] PerformanceControlRows() => ShowDeviceControl() ? [PerformanceControlRow(), .. KeepAppRows()] : [];

        /// <summary>
        /// The normal settings, for Home and games without a preset (performance.power): under Scarlett's control each
        /// power source's way and its value as a game preset's editor shows them, and the frame rate limit where the
        /// driver has one; while another app has control, that it decides the watts and Scarlett's aren't used. Then the power
        /// levels, Stop boosting, CPU boost, fan mode and charge limit. On a PC without power control, the frame rate limit alone.
        /// </summary>
        private PadRow[] PerformancePowerRows()
        {
            var frameLimit = NormalFrameLimitRow();
            if (!PowerService.Supported) return frameLimit is { } only ? [PadRow.Section(L10n.Get("NormalSettingsSection")), only] : [];
            bool ways = PowerService.ScarlettControl;
            var rows = new List<PadRow>
            {
                PadRow.Section(L10n.Get(ways ? "NormalSettingsSection" : "Power")),
                ways ? NormalPowerRow(PowerSource.Battery) : OtherAppPowerRow(PowerSource.Battery),
                ways ? NormalPowerRow(PowerSource.Plugged) : OtherAppPowerRow(PowerSource.Plugged),
            };
            if (frameLimit != null) rows.Add(frameLimit);
            if (PowerService.BoostWaitsForHelper) rows.Add(BoostWaitsRow());
            if (Services.Devices.Handheld.Current.PowerLevels is { } levels) rows.AddRange(PowerLevelRows(levels));
            rows.Add(StopBoostingRow()); // greyed out with the reason where it can't be used
            if (PowerService.CanBoost) rows.AddRange(BoostLimitsRow());
            rows.Add(CpuBoostRow());
            if (Services.Devices.Handheld.Current.Thermal is { Available: true } thermal)
            {
                rows.Add(FanModeRow(thermal));
                if (thermal.Curve is { } curve) rows.Add(FanCurveRow(curve));
            }
            if (Services.Devices.Handheld.Current.ChargeLimit is { } charge) rows.Add(ChargeLimitRow(charge));
            if (WindowsPower.Offered) rows.AddRange(WindowsPowerRows());
            return rows.ToArray();
        }

        /// <summary>What the device does while a game starts (performance.launching): Quick launch.</summary>
        private static PadRow[] LaunchingRows() => QuickLaunch.Offered
            ? [PadRow.Section(L10n.Get("LaunchingSection")), new PadRow
            {
                Label = L10n.Get("QuickLaunch"), Glyph = "\uE768",
                Detail = L10n.Get("QuickLaunchDescription"),
                Blocked = NeedsPerformanceControl,
                IsOn = () => QuickLaunch.On,
                Adjust = _ => QuickLaunch.Set(!QuickLaunch.On),
            }]
            : [];

        /// <summary>
        /// Right above the power levels while Scarlett's helper is too old to let limits boost: A starts its update at once,
        /// the same switch as choosing Scarlett again under Performance control. The page is built again after it.
        /// </summary>
        private PadRow BoostWaitsRow() => new()
        {
            Label = L10n.Get("LimitsDontBoostYet"), Glyph = "\uE895",
            Detail = L10n.Get("LimitsDontBoostYetDescription"),
            Value = () => L10n.Get("UpdateNow"),
            Invoke = () => _controlSwitch.SwitchControl(null),
        };

        /// <summary>
        /// Video memory, where the device has it, in a section of its own (performance.videoMemory): it is the firmware's
        /// own setting, whoever controls performance.
        /// </summary>
        private PadRow[] VideoMemoryRows() =>
            ShownGraphicsMemory() is { } memory ? [PadRow.Section(L10n.Get("VideoMemory")), VideoMemoryRow(memory)] : [];

        /// <summary>
        /// Who controls performance and the built-in controls: Scarlett, or one of the control apps found on the device
        /// (the maker's first). Always a list to pick from, never a two-way switch stepped with ←/→: every switch is an
        /// admin prompt, so getting to the app you want never goes through another one. While an app outside the list
        /// has the device (Handheld Companion), its name shows as the value and no option is ticked. Other control apps
        /// that run beside the one in control are named in a quiet line, with what they both act on.
        /// </summary>
        private PadRow PerformanceControlRow()
        {
            var choices = PowerService.ControlChoices;
            _controlChoicesShown = ControlSwitchFlow.ControlChoicesKey();
            var options = new List<string> { "Scarlett" };
            options.AddRange(choices.Select(app => app.Name));
            int Current()
            {
                if (PowerService.ScarlettControl) return 0;
                // Switched off: nothing is in control, so nothing is ticked, and choosing it turns it on.
                if (PowerService.NothingInControl) return -1;
                string owner = PowerService.ControlOwner.Id;
                for (int i = 0; i < choices.Count; i++)
                    if (choices[i].Id == owner) return i + 1;
                return -1;
            }
            // The app in control, chosen again: the switch to it runs again and turns off the switchable apps running
            // beside it that aren't kept (one approval). Nothing to turn off: nothing happens, as for any other picker.
            // Scarlett chosen again while its helper needs renewing runs the handoff again, which renews it.
            List<string> ToTurnOff(int i)
            {
                if (i == 0 || i != Current()) return new List<string>();
                var status = PowerService.ControlStatus;
                return ControlSwitchFlow.NotKept(status).Where(app => app.Scripted && app.Id != choices[i - 1].Id).Select(app => app.Name).ToList();
            }
            UIElement OptionPreview(int i)
            {
                string text = i == 0 ? L10n.Get("DeviceControlScarlettDescription")
                    : L10n.Format("DeviceControlAppDescription", choices[i - 1].Name);
                var preview = new StackPanel { Spacing = 10 };
                preview.Children.Add(new TextBlock { Text = text, FontSize = TypeRamp.Subtitle, TextWrapping = TextWrapping.WrapWholeWords });
                if (i == Current())
                {
                    preview.Children.Add(new TextBlock { Text = L10n.Get("DeviceControlInControlNow"), FontSize = TypeRamp.Body, Opacity = 0.7 });
                    if (ControlSwitchFlow.AlsoRunningNote(PowerService.ControlStatus) is { } also)
                        preview.Children.Add(new TextBlock { Text = also, FontSize = TypeRamp.Body, Opacity = 0.7, TextWrapping = TextWrapping.WrapWholeWords });
                    if (ToTurnOff(i) is { Count: > 0 } off)
                        preview.Children.Add(new TextBlock { Text = L10n.Format("ChooseAgainToTurnOff0", ControlSwitchFlow.JoinNames(off)), FontSize = TypeRamp.Body, TextWrapping = TextWrapping.WrapWholeWords });
                }
                else if (i > 0 && PowerService.NothingInControl && choices[i - 1].Id == PowerService.ControlOwner.Id)
                    preview.Children.Add(new TextBlock { Text = L10n.Get("DeviceControlSwitchedOffNow"), FontSize = TypeRamp.Body, TextWrapping = TextWrapping.WrapWholeWords });
                return preview;
            }
            return new()
            {
                Label = L10n.Get("PerformanceControl"), Glyph = "\uE945",
                Detail = DeviceProfile.IsLivingRoom ? PowerService.Oem(L10n.Get("PerformanceControlLivingRoom"))
                    : PowerService.UnavailableReason ?? PowerService.Oem(L10n.Get("PerformanceControlDescription")),
                // Still switchable back to Armoury Crate on a device where Scarlett can't control power.
                Enabled = PowerService.Supported || PowerService.ScarlettControl || PowerService.NothingInControl,
                ChoiceList = true,
                Options = options,
                Selected = Current,
                Value = () => PowerService.ScarlettControl ? "Scarlett" : PowerService.OemSoftwareShown,
                Note = () => PowerService.NothingInControl ? L10n.Format("NothingInControlNote0", PowerService.OemSoftware)
                    : PowerService.HelperNeedsRenewal ? L10n.Get("LegionHelperRenewNote") : ControlSwitchFlow.AlsoRunningNote(PowerService.ControlStatus)
                    ?? (MakerReturn.TaskMissing ? PowerService.Oem(L10n.Get("MakerReturnNote")) : null),
                // SwitchControl rebuilds Settings once the change is through.
                Choose = i => _controlSwitch.SwitchControl(i == 0 ? null : choices[i - 1].Id),
                ChooseAgain = i => HelperRenewal.ChooseAgain(i, ToTurnOff(i).Count > 0, PowerService.HelperNeedsRenewal, i > 0 && choices[i - 1].Off)
                    || (i == 0 && MakerReturn.TaskMissing),
                PreviewOption = OptionPreview,
            };
        }

        /// <summary>
        /// Under Performance control, one switch per app that can run beside the one in control on purpose (G-Helper for
        /// its fans or lighting): kept, it is left alone by every switch and Scarlett stops asking about it.
        /// </summary>
        private static IEnumerable<PadRow> KeepAppRows()
        {
            foreach (var app in PowerService.KeepChoices)
            {
                string id = app.Id;
                yield return new PadRow
                {
                    Label = L10n.Format("KeepAppRunning0", app.Name), Glyph = "\uE718", Indent = true,
                    Detail = L10n.Format(app.Scripted ? "KeepAppRunningDescription0" : "KeepAppRunningUnscriptedDescription0", app.Name),
                    IsOn = () => PowerService.IsKept(id),
                    // SetKept raises ControlStatusChanged, which refreshes Settings (OnControlStatusChanged).
                    Adjust = _ => PowerService.SetKept(id, !PowerService.IsKept(id)),
                };
            }
        }

        /// <summary>Charge limit, through the same command the in-game menu and the Command Center widget use.</summary>
        private PadRow ChargeLimitRow(Services.Devices.IChargeLimit charge)
        {
            static int Current() => SettingsStore.Data.ChargeLimit is int limit and > 0 ? limit : 100;
            var limits = charge.Choices;
            return new()
            {
                Label = L10n.Get("ChargeLimit"), Glyph = "",
                Detail = L10n.Get(charge.DescriptionKey),
                Blocked = () => charge.UnsupportedReasonKey is { } reason ? L10n.Get(reason) : null,
                Options = limits.Select(limit => $"{limit}%").ToArray(),
                Selected = () => Math.Max(0, Array.IndexOf(limits, Current())),
                // A limit the device refused isn't kept, so the row keeps showing the truth. A Legion Go answers later: the
                // shell says so then, and the limit goes back (CommandCenterBridge.ChargeLimitRefused).
                Choose = i =>
                {
                    if (CommandCenterBridge.Run(new JsonObject { ["t"] = "charge", ["v"] = limits[i] }) != null)
                        Host.ShowToast(L10n.Get("ChargeLimitNotChanged"), NoticeKind.Error);
                },
                // The device can't be asked for its limit, and one set elsewhere (Armoury Crate, before Scarlett had the
                // device) stays in force: until Scarlett sets one the row shows 100% and could be at 80%. So the option
                // shown as current is sent again too; otherwise choosing 100% there would change nothing.
                ChooseAgain = _ => true,
            };
        }

        /// <summary>The size stored for the next start when Settings first read it this run, null until then: what is in use now, unless changed before.</summary>
        private static long? _videoMemoryFirstRead;

        /// <summary>Settings follows reads of video memory that finish in the background (a Legion's, through its helper).</summary>
        private bool _watchingVideoMemory;

        /// <summary>What the last build showed of video memory (whether it was there, and its sizes): a read that changes it builds Settings again.</summary>
        private string? _videoMemoryShown;

        /// <summary>
        /// The device's video memory, read again for this build of Settings, where the firmware has it; null otherwise.
        /// Where the read finishes in the background, the row comes (or goes) when it does.
        /// </summary>
        private Services.Devices.IGraphicsMemory? ShownGraphicsMemory()
        {
            if (Services.Devices.Handheld.Current.GraphicsMemory is not { } memory) return null;
            if (!_watchingVideoMemory)
            {
                _watchingVideoMemory = true;
                var ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                memory.Changed += () => ui?.TryEnqueue(() =>
                {
                    // The sizes are the row's options and its presence is the build's: those need a new build, the stored size only a refresh.
                    if (VideoMemoryShownKey(memory) != _videoMemoryShown) Settings.Rebuild();
                    else Settings.Refresh();
                });
            }
            memory.Refresh();
            _videoMemoryShown = VideoMemoryShownKey(memory);
            if (!memory.Available) return memory.UnavailableReasonKey != null ? memory : null;
            _videoMemoryFirstRead ??= memory.StoredMb;
            return memory;
        }

        private static string VideoMemoryShownKey(Services.Devices.IGraphicsMemory memory) =>
            memory.Available ? string.Join(",", memory.ChoicesMb) : memory.UnavailableReasonKey ?? "";

        /// <summary>
        /// Video memory: the sizes the firmware offers, the one stored for the next start ticked (none while it reads as
        /// a size Scarlett doesn't know), and, in a quiet line, what Windows reports in use now and whether the stored
        /// size waits for a restart. A size chosen is written at once; Scarlett then offers to restart the device.
        /// </summary>
        private PadRow VideoMemoryRow(Services.Devices.IGraphicsMemory memory)
        {
            // A device known to have it that can't be asked yet (a Legion's older helper), or whose firmware gave no sizes: the row says why.
            if (!memory.Available)
                return new()
                {
                    Label = L10n.Get("VideoMemory"), Glyph = "\uE950",
                    Detail = L10n.Get("VideoMemoryDescription"),
                    Blocked = () => memory.UnavailableReasonKey is { } reason ? L10n.Get(reason) : null,
                };
            var sizes = memory.ChoicesMb.ToArray();
            string? Note()
            {
                long? inUse = GpuMemoryInUse.Megabytes;
                var parts = new List<string>();
                if (inUse is long used) parts.Add(L10n.Format("VideoMemoryInUseNow0", VideoMemoryRules.Size(used)));
                if (VideoMemoryRules.AppliesAfterRestart(memory.StoredMb, _videoMemoryFirstRead, inUse)) parts.Add(L10n.Get("VideoMemoryAppliesAfterRestart"));
                return parts.Count > 0 ? string.Join(" · ", parts) : null;
            }
            return new()
            {
                Label = L10n.Get("VideoMemory"), Glyph = "\uE950",
                Detail = L10n.Get("VideoMemoryDescription"),
                // Each choice is a firmware write and a restart question: never stepped through with ←/→.
                ChoiceList = true,
                Options = sizes.Select(VideoMemorySize).ToArray(),
                Selected = () => memory.StoredMb is long stored ? Array.IndexOf(sizes, stored) : -1,
                Note = Note,
                Choose = i => ChooseVideoMemory(memory, sizes[i]),
            };
        }

        private static string VideoMemorySize(long megabytes) => megabytes == 0 ? L10n.Get("VideoMemoryAuto") : VideoMemoryRules.Size(megabytes);

        /// <summary>A size is being written (a Legion's helper can take seconds): another choice meanwhile does nothing.</summary>
        private bool _videoMemoryWriting;

        /// <summary>
        /// Write a size (the one stored already does nothing). Refused: an error, and the row shows what the firmware reads.
        /// Taken: a question offers to restart the device now, naming the games that close with it; no leaves the size for
        /// the next start, which the row's note says.
        /// </summary>
        private async void ChooseVideoMemory(Services.Devices.IGraphicsMemory memory, long megabytes)
        {
            // A firmware write: Settings' list holds it back in a theme preview already, and so does this, as close to it
            // as the row goes (docs/theme-packages.md, section 4).
            if (memory.StoredMb == megabytes || _videoMemoryWriting || ThemePreview.Holds(PreviewGate.Performance)) return;
            bool taken;
            _videoMemoryWriting = true;
            try { taken = await memory.Set(megabytes); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[VideoMemory] {megabytes} MB not written: {ex.GetType().Name} {ex.Message}");
                taken = false;
            }
            finally { _videoMemoryWriting = false; }
            Settings.Refresh();
            if (!taken)
            {
                Host.ShowToast(L10n.Get("VideoMemoryNotChanged"), NoticeKind.Error);
                return;
            }
            string question = megabytes == 0 ? L10n.Get("VideoMemoryRestartAutoQuestion")
                : L10n.Format("VideoMemoryRestartQuestion0", VideoMemoryRules.Size(megabytes));
            var games = GamesClosedByRestart();
            if (games.Count == 1) question += "\n\n" + L10n.Format("GameClosesWithoutSaving0", games[0]);
            else if (games.Count > 1) question += "\n\n" + L10n.Format("GamesCloseWithoutSaving0", string.Join(", ", games));
            Host.Confirm(PanelSide.Full, question, L10n.Get("RestartNow"), PowerActions.Restart);
        }

        /// <summary>The games running or frozen in Quick Resume, by name: a restart of the device closes them without saving.</summary>
        private static List<string> GamesClosedByRestart()
        {
            HomeFeed.ConfirmOpen();
            var names = new List<string>();
            foreach (var game in PowerService.RunningGames())
                if (!game.IsApp && !names.Contains(game.Name)) names.Add(game.Name);
            foreach (var frozen in QuickResume.Games)
                if (!names.Contains(frozen.Name)) names.Add(frozen.Name);
            return names;
        }

        /// <summary>
        /// "Scarlett · RSR off": who controls performance (where that can change), "G-Helper +1" while other control apps
        /// run beside it, and RSR (where the driver has it).
        /// </summary>
        private static string PerformanceSummary()
        {
            var parts = new List<string>();
            if (ShowDeviceControl())
            {
                int others = PowerService.ControlStatus.AlsoRunning.Count;
                parts.Add((PowerService.ScarlettControl ? "Scarlett" : PowerService.OemSoftwareShown) + (others > 0 ? $" +{others}" : ""));
            }
            var rsr = AmdGraphics.Read().Rsr;
            if (rsr.Supported) parts.Add(L10n.Get(rsr.On ? "RsrOn" : "RsrOff"));
            return string.Join(" · ", parts);
        }

        /// <summary>
        /// The AMD driver's graphics options (performance.graphics). The whole section is left out when the driver offers
        /// none of them: each row is blocked on its own feature's support, and every one would be.
        /// </summary>
        private IReadOnlyList<PadRow> GraphicsSettingsRows()
        {
            var amd = AmdGraphics.Read();
            if (!amd.Fsr4.Supported && !amd.Rsr.Supported && !amd.Rsr.Waiting && !amd.FrameGen.Supported && !amd.Sharpening.Supported) return [];
            // Without the AMD driver's support a row can't be used ("Not available" before, now with the reason).
            string? Unsupported(AmdGraphics.Feature f) => f.Supported || f.Waiting ? null : L10n.Get("NotAvailableWithThisGraphicsDriver");
            string? Needs(AmdGraphics.Feature f, string parent) => Unsupported(f) ?? (f.On ? null : L10n.Format("Needs0", L10n.Get(parent)));
            string Amount(AmdGraphics.Feature f) => !f.Supported || !f.On || f.Max <= f.Min ? "—" : $"{100 * (f.Sharpness - f.Min) / (f.Max - f.Min)}%";
            int Nudge(AmdGraphics.Feature f, int dir) => Math.Clamp(f.Sharpness + dir * Math.Max(1, (f.Max - f.Min) / 10), f.Min, f.Max);
            void Report(string? error) { if (error != null) Host.ShowToast(error, NoticeKind.Error); }

            return new List<PadRow>
            {
                PadRow.Section(L10n.Get("AMDRadeon")),
                new() { Label = L10n.Get("Fsr4Upscaling"), Glyph = "",
                    Detail = L10n.Get("Fsr4UpscalingDescription"),
                    IsOn = () => AmdGraphics.Read().Fsr4.On, Blocked = () => Unsupported(AmdGraphics.Read().Fsr4),
                    Adjust = _ => Report(AmdGraphics.SetFsr4(!AmdGraphics.Read().Fsr4.On)) },
                new() { Label = L10n.Get("RSRRadeonSuperResolution"), Glyph = "",
                    Detail = L10n.Get("RSRRadeonSuperResolutionDescription"),
                    IsOn = () => AmdGraphics.Read().Rsr.Wanted, Blocked = () => Unsupported(AmdGraphics.Read().Rsr),
                    Adjust = _ => Report(AmdGraphics.SetRsr(!AmdGraphics.Read().Rsr.Wanted, null)) },
                new() { Label = L10n.Get("RSRSharpness"), Glyph = "",
                    Stepper = true, Indent = true, Blocked = () => Needs(AmdGraphics.Read().Rsr, "RSRRadeonSuperResolution"),
                    Value = () => Amount(AmdGraphics.Read().Rsr),
                    Adjust = dir => { var f = AmdGraphics.Read().Rsr; if (f.On) Report(AmdGraphics.SetRsr(null, Nudge(f, dir))); } },
                new() { Label = L10n.Get("FrameGenerationAFMF"), Glyph = "",
                    Detail = L10n.Get("FrameGenerationAFMFDescription"),
                    IsOn = () => AmdGraphics.Read().FrameGen.On, Blocked = () => Unsupported(AmdGraphics.Read().FrameGen),
                    Adjust = _ => Report(AmdGraphics.SetFrameGen(!AmdGraphics.Read().FrameGen.On)) },
                new() { Label = L10n.Get("ImageSharpening"), Glyph = "",
                    Detail = L10n.Get("ImageSharpeningDescription"),
                    IsOn = () => AmdGraphics.Read().Sharpening.On, Blocked = () => Unsupported(AmdGraphics.Read().Sharpening),
                    Adjust = _ => Report(AmdGraphics.SetSharpening(!AmdGraphics.Read().Sharpening.On, null)) },
                new() { Label = L10n.Get("SharpeningAmount"), Glyph = "",
                    Stepper = true, Indent = true, Blocked = () => Needs(AmdGraphics.Read().Sharpening, "ImageSharpening"),
                    Value = () => Amount(AmdGraphics.Read().Sharpening),
                    Adjust = dir => { var f = AmdGraphics.Read().Sharpening; if (f.On) Report(AmdGraphics.SetSharpening(null, Nudge(f, dir))); } },
            };
        }

        /// <summary>
        /// Settings → Performance: Scarlett's own frame limiter, a switch (on by default) beside the AMD options, where the
        /// driver has a frame rate limit (the limit itself is chosen in the menu, per game or as the default). Shown as
        /// unavailable in a build made without the library. Smart App Control is only looked at once the switch is on.
        /// </summary>
        private static IReadOnlyList<PadRow> FrameLimiterRows()
        {
            if (!AmdGraphics.Read().FrameLimit.Supported) return [];
            return new List<PadRow>
            {
                PadRow.Section(L10n.Get("FrameRateLimit")),
                new() { Label = L10n.Get("OwnFrameLimiter"), Glyph = "\uE916",
                    Detail = L10n.Get("OwnFrameLimiterDescription"),
                    Blocked = () => Services.FrameLimiter.LimiterFiles.InThisBuild ? null : L10n.Get("OwnFrameLimiterNotInBuild"),
                    // Read only once the switch is on (and then once a run).
                    Note = () => Services.FrameLimiter.GameLimiter.On && Services.FrameLimiter.LimiterFiles.InThisBuild && Services.FrameLimiter.SmartAppControl.On
                        ? L10n.Get("FrameLimitSmartAppControl") : null,
                    IsOn = () => SettingsStore.Data.OwnFrameLimiter,
                    Adjust = _ => Services.FrameLimiter.GameLimiter.SetOn(!SettingsStore.Data.OwnFrameLimiter) },
            };
        }

        /// <summary>Settings → Performance: whether it was found, the shortcut Scarlett presses, and its own window.</summary>
        private IReadOnlyList<PadRow> LosslessScalingSettingsRows()
        {
            LosslessScaling.Refresh();
            var rows = new List<PadRow>
            {
                PadRow.Section("Lossless Scaling"),
                new() { Label = L10n.Get("LosslessStatus"), Glyph = "", Fact = true,
                    Detail = L10n.Get("LosslessStatusDescription"),
                    Value = () => !LosslessScaling.Installed ? L10n.Get("LosslessNotFound") : L10n.Get(LosslessScaling.Running ? "Running" : "Installed") },
            };
            if (!LosslessScaling.Installed) return rows;
            var shortcut = LosslessScaling.Shortcut;
            rows.Add(new() { Label = L10n.Get("LosslessShortcut"), Glyph = "", Fact = true,
                Detail = shortcut.Source switch
                {
                    LosslessShortcutSource.Settings => L10n.Get("LosslessShortcutFromSettings"),
                    LosslessShortcutSource.Unsupported => L10n.Format("LosslessShortcutUnsupported0", shortcut.Raw ?? ""),
                    _ => L10n.Get("LosslessShortcutDefault"),
                },
                Value = () => LosslessScaling.Shortcut is { Combo: not 0 } current ? ControllerMap.KeyName(current.Combo) : "—" });
            rows.Add(new() { Label = L10n.Get("LosslessFrameGeneration"), Glyph = "\uE8B2", Fact = true,
                Detail = L10n.Get(LosslessScaling.NeverOpened ? "LosslessOpenOnceDescription" : "LosslessFrameGenerationSettingsDescription"),
                Value = () => L10n.Get(LosslessScaling.SettingsEditable ? "LosslessFrameGenReady" : "LosslessFrameGenUnavailable") });
            rows.Add(new() { Label = L10n.Get("LosslessOpen"), Glyph = "",
                Detail = L10n.Get("LosslessOpenDescription"),
                Invoke = () => { if (!ThemePreview.Holds(PreviewGate.Performance)) LosslessScaling.Open(TimeSpan.Zero); } });
            return rows;
        }

        // Power: CPU boost and fan mode, through the same commands as the in-game menu and the Command Center widget.
        // Like the power limits, they're Scarlett's only while it controls performance.

        private static string? NeedsPerformanceControl() => PowerService.ScarlettControl ? null : L10n.Get("NeedsScarlettPerformanceControl");

        /// <summary>
        /// Stop boosting: the power limits without the boost above them, for every level and for watts set by hand. Under it
        /// what the normal limit does, or that the running game's preset has its own choice. It is the normal setting, which
        /// presets without their own follow (GamePresets.SetNormalStopBoosting). Apart from CPU boost, the row below.
        /// </summary>
        private PadRow StopBoostingRow() => new()
        {
            Label = L10n.Get("StopBoosting"), Glyph = "\uE71A",
            Detail = L10n.Format("StopBoostingDescription0", PowerService.MakersSoftware),
            Blocked = PowerService.StopBoostingBlocked,
            Note = () => GamePresets.OwnStopBoosting is { } game ? L10n.Format("StopBoostingPresetKeeps0", game.Name)
                : PowerService.BoostLine(PowerService.DefaultWatts(PowerService.Source), PowerService.Source,
                    level: DynamicPowerControl.Way(null, PowerService.Source) != PowerWay.Manual, stopped: GamePresets.NormalStopBoosting),
            IsOn = () => GamePresets.NormalStopBoosting,
            Adjust = _ =>
            {
                if (CommandCenterBridge.Run(new JsonObject { ["t"] = "stopBoosting", ["on"] = !GamePresets.NormalStopBoosting, ["scope"] = "default" }) != null)
                    Host.ShowToast(L10n.Get("StopBoostingNotChanged"), NoticeKind.Error);
            },
        };

        private PadRow CpuBoostRow() => new()
        {
            Label = L10n.Get("CpuBoost"), Glyph = "",
            Detail = L10n.Get("CpuBoostDescription"),
            Blocked = NeedsPerformanceControl,
            // Unreadable counts as on: Windows' plans boost unless told otherwise.
            IsOn = () => CpuBoost.Get() ?? true,
            Adjust = _ =>
            {
                if (CommandCenterBridge.Run(new JsonObject { ["t"] = "boost", ["on"] = !(CpuBoost.Get() ?? true) }) != null)
                    Host.ShowToast(L10n.Get("CpuBoostNotChanged"), NoticeKind.Error);
            },
        };

        /// <summary>
        /// Windows' power mode and its EPP (shown as a CPU / GPU balance, where there are integrated graphics), for battery and
        /// plugged in (WindowsPower). They are Windows' own settings, so unlike CPU boost they work whoever controls
        /// performance. Y on a balance row resets the one shown to the device's default.
        /// </summary>
        private IEnumerable<PadRow> WindowsPowerRows()
        {
            void Run(PowerSource source, string type, JsonNode? value)
            {
                var cmd = new JsonObject { ["t"] = type, ["v"] = value, ["src"] = source == PowerSource.Plugged ? "plugged" : "battery" };
                if (CommandCenterBridge.Run(cmd) != null) Host.ShowToast(L10n.Get("WindowsPowerNotChanged"), NoticeKind.Error);
            }
            var modes = WindowsPowerRules.Modes;
            yield return PadRow.Section(L10n.Get("WindowsPower"));
            foreach (var source in new[] { PowerSource.Battery, PowerSource.Plugged })
            {
                bool battery = source == PowerSource.Battery;
                yield return new()
                {
                    Label = L10n.Get(battery ? "WindowsPowerModeOnBattery" : "WindowsPowerModePluggedIn"), Glyph = battery ? "\uE859" : "\uE83E",
                    Detail = L10n.Get("WindowsPowerModeDescription"),
                    Options = modes.Select(mode => L10n.Get(mode.Key)).ToArray(),
                    Blocked = () => WindowsPowerRules.HeldKey(WindowsPower.HeldBy(source)) is { } why ? L10n.Get(why) : null,
                    Selected = () => WindowsPowerRules.IndexOf(WindowsPower.Mode(source)),
                    Choose = i => Run(source, "winMode", modes[i].Id),
                };
                if (!IntegratedGpu.Present) continue;
                yield return new()
                {
                    Label = L10n.Get(battery ? "CpuGpuBalanceOnBattery" : "CpuGpuBalancePluggedIn"), Glyph = "\uE9D9", Indent = true, Stepper = true,
                    Detail = L10n.Get("CpuGpuBalanceDescription"),
                    Blocked = () => WindowsPower.Epp(source) == null ? L10n.Get("NotAvailable")
                        : WindowsPower.HeldBy(source) == WindowsPowerRules.Saver ? L10n.Get("WindowsPowerEnergySaver") : null,
                    Value = () => WindowsPower.Epp(source) is int epp ? WindowsPowerRules.Split(epp) : "—",
                    Fraction = () => WindowsPower.Epp(source) is int epp ? WindowsPowerRules.CpuShare(epp) : 0,
                    Adjust = dir =>
                    {
                        if (WindowsPower.Epp(source) is int now && WindowsPowerRules.StepBalance(now, dir) is var next && next != now) Run(source, "epp", next);
                    },
                    ExtraLabel = () => WindowsPower.EppDiffers(source) ? L10n.Get("ResetToDefault") : null,
                    ExtraAction = () => { if (WindowsPower.EppDiffers(source)) Run(source, "epp", null); },
                };
            }
        }

        private static PadRow FanModeRow(Services.Devices.IThermalControl thermal) => new()
        {
            Label = L10n.Get("FanMode"), Glyph = "",
            Detail = Services.Devices.ClawExModel.Current ? "Automatic leaves fan control to the firmware. Full speed raises both fans; Custom uses the seven-point curve with factory minimums. Experimental." : L10n.Get(thermal.DescriptionKey),
            Blocked = () => NeedsPerformanceControl() ?? (thermal.UnsupportedReasonKey is { } reason ? L10n.Get(reason) : null),
            Options = thermal.Choices.Select(choice => L10n.Get(choice.Key)).ToArray(),
            Selected = () => System.Array.FindIndex(thermal.Choices, choice => choice.Id == thermal.Normalize(SettingsStore.Data.FanMode)),
            Choose = i => CommandCenterBridge.Run(new JsonObject { ["t"] = "fanMode", ["v"] = thermal.Choices[i].Id }),
        };

        /// <summary>
        /// On a device with power levels of its own (a Legion Go's): which preset Silent, Performance and Turbo follow (the
        /// maker's own modes first), "(changed)" while a level is set apart from it; under it one row per level, stepped
        /// within the device's range and kept between its neighbours, with what it runs as; and, only while changed, a row
        /// that puts the preset's values back. Each change is in force at once (the device's IPowerLevels saves it and
        /// applies it); the rows are built again when the preset turns changed or unchanged, for the reset row.
        /// </summary>
        private IEnumerable<PadRow> PowerLevelRows(Services.Devices.IPowerLevels levels)
        {
            string PresetName(string preset) => L10n.Get(levels.PresetKey(preset));
            // Home's hero and the Default rows show the levels' watts (PowerService.Describe): they follow the change.
            void AfterLevelChange(bool changedBefore)
            {
                HostEvents.SettingChanged(nameof(ScarlettSettingsData.PowerLevelWatts));
                if (levels.Changed != changedBefore) Settings.Rebuild();
            }
            var presets = levels.Presets;
            yield return new PadRow
            {
                Label = L10n.Get("PowerLevels"), Glyph = "\uEC4A",
                Detail = L10n.Get(levels.DescriptionKey),
                Blocked = NeedsPerformanceControl,
                // A list, so its value can say "(changed)"; the preset in use chosen again puts its values back.
                ChoiceList = true,
                ChooseAgain = _ => levels.Changed,
                Options = presets.Select(PresetName).ToArray(),
                Selected = () => Array.IndexOf(presets, levels.Preset),
                Value = () => levels.Changed ? L10n.Format("PowerLevelsChanged0", PresetName(levels.Preset)) : PresetName(levels.Preset),
                Choose = i =>
                {
                    bool before = levels.Changed;
                    levels.SetPreset(presets[i]);
                    HostEvents.SettingChanged(nameof(ScarlettSettingsData.PowerLevelPreset));
                    if (before) Settings.Rebuild();
                },
            };
            foreach (var level in new[] { "silent", "perf", "turbo" })
            {
                yield return new PadRow
                {
                    Label = L10n.Get(LevelWatts.NameKey(level)), Glyph = "\uE945", Indent = true, Stepper = true,
                    Blocked = NeedsPerformanceControl,
                    Value = () => levels.Watts(level) is int w ? $"{w} W" : "—",
                    Note = () => levels.LevelNoteKey(level) is { } note ? L10n.Get(note)
                        : levels.Watts(level, PowerSource.Plugged) is int plugged && plugged != levels.Watts(level) ? L10n.Format("PowerLevelPluggedIn0", plugged) : null,
                    Fraction = () => levels.Watts(level) is int w
                        ? Math.Clamp((w - PowerService.MinWatts) / (double)Math.Max(1, PowerService.MaxWatts - PowerService.MinWatts), 0, 1) : 0,
                    Adjust = dir =>
                    {
                        if (levels.Watts(level) is not int now) return;
                        var (low, high) = levels.Range(level);
                        int next = Math.Clamp(now + dir, low, high);
                        if (next == now) return;
                        bool before = levels.Changed;
                        levels.SetWatts(level, next);
                        AfterLevelChange(before);
                    },
                };
            }
            if (levels.Changed)
                yield return new PadRow
                {
                    Label = L10n.Format("ResetPowerLevelsTo0", PresetName(levels.Preset)), Glyph = "\uE777", Indent = true,
                    Detail = L10n.Get("ResetPowerLevelsDescription"),
                    Blocked = NeedsPerformanceControl,
                    Invoke = () =>
                    {
                        levels.Reset();
                        AfterLevelChange(changedBefore: true);
                    },
                };
        }

        /// <summary>
        /// A power source's row while another app (Armoury Crate, Legion Space) controls performance. Scarlett writes no
        /// limit and switches none of that app's modes then, so nothing can be chosen here: it names the app and says the
        /// watts set in Scarlett aren't used. Those stay saved for when Scarlett has control again.
        /// </summary>
        private static PadRow OtherAppPowerRow(PowerSource source) => new()
        {
            Label = L10n.Get(source == PowerSource.Battery ? "OnBattery" : "PluggedIn"),
            Glyph = source == PowerSource.Battery ? "\uE859" : "\uE83E",
            Value = () => PowerService.OemSoftwareShown,
            Blocked = () => L10n.Format(PowerService.NothingInControl ? "NothingInControlInSettings0" : "PowerSetByOtherApp0", PowerService.OemSoftware),
        };
    }
}
