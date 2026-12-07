using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    // The pages for features that need a choice, shown by two screens: the "Scarlett updated" screen (UpdatePage) to
    // people who had Scarlett before the feature, each once per install, and first-run setup (OnboardingPage) to
    // everyone else. Each screen hosts them through IFeatureStepHost and keeps its own FeatureSteps for the answers.
    //
    // To add a step for a future release, add a Step to Catalogue below, in the order the update screen should show it:
    //  - a new Id that is never reused or renamed (it is saved in SeenUpdateSteps once offered);
    //  - AppliesHere: whether the feature exists on this device, asked once when the update screen opens;
    //  - Wanted: whether the page still belongs in the update screen given the earlier answers (usually always);
    //  - Render: the page, built from the host's helpers, with the answer kept in a field filled from settings in Load;
    //  - Apply: saves that answer. It runs only after the last page, so going Back or closing Scarlett changes nothing.
    // A fresh install marks every step as seen, so a step only the update screen has is never asked of someone who
    // installs that version or a later one. Give it a place in first-run setup too: a page in SetupFlow.Step and
    // SetupFlow.Order (with a fact that stays true while the page might still come, so the page count never grows),
    // filled in OnboardingPage.FactsFor and mapped to the Id in OnboardingPage.FeatureId. Features that need no
    // decision belong in the changelog only: its notes are the update screen's first page.

    /// <summary>What a screen gives the feature pages: its buttons, hint, Back and Next, and how it shows previews.</summary>
    internal interface IFeatureStepHost
    {
        /// <summary>The answers are for a living-room PC (in setup, the device chosen there, not saved yet).</summary>
        bool LivingRoom { get; }
        /// <summary>Scarlett controls performance, which some holds need. Setup says yes until its Device control page is answered.</summary>
        bool ScarlettControl { get; }
        /// <summary>The page on screen is the last one, so its button finishes.</summary>
        bool OnLastPage { get; }
        Control? InitialFocus { set; }
        /// <summary>A list whose preview follows the selection; Up and Down move through it, A picks the selected one.</summary>
        List<(Button Button, Action ShowPreview)> Browse { get; }
        int BrowseFocus { set; }
        Button AddAction(string label, Action action, bool primary = false);
        void AddBack();
        Button MakeButton(object content, Action action, bool primary = false);
        Button Choice(string label, string? description, bool selected, Action action);
        void SetHint(string text);
        void Next();
        /// <summary>Left and Right on <paramref name="button"/> step its value (A steps it forward).</summary>
        void AddCycle(Button button, Action<int> cycle);
        /// <summary>Runs <paramref name="show"/> once the selection has rested for a moment (see UpdatePage.ShowPreviewSoon).</summary>
        void ShowPreviewSoon(Action show);
        /// <summary>The step with this id is on screen.</summary>
        bool IsOnScreen(string id);
        /// <summary>A step may have come or gone (the emulator search finished): count the pages again.</summary>
        void PagesChanged();
    }

    internal sealed class FeatureSteps
    {
        internal sealed record Step(
            string Id,
            Func<FeatureSteps, bool> AppliesHere,
            Func<FeatureSteps, bool> Wanted,
            Func<FeatureSteps, UIElement> Render,
            Action<FeatureSteps> Apply);

        internal const string EnhancedSleepId = FeatureStepIds.EnhancedSleep, SleepAnimationId = FeatureStepIds.SleepAnimation,
            HoldShortcutsId = FeatureStepIds.HoldShortcuts, EmulatedGamesId = FeatureStepIds.EmulatedGames,
            SettingsLayoutId = FeatureStepIds.SettingsLayout, DiscordId = FeatureStepIds.Discord, HibernateId = FeatureStepIds.Hibernate;

        internal static readonly Step[] Catalogue =
        {
            // 0.2.0
            new(EnhancedSleepId, steps => steps.SleepCanRun(steps._host.LivingRoom), _ => true,
                steps => steps.RenderEnhancedSleep(), steps => steps.ApplyEnhancedSleep()),
            // Enhanced sleep's Hibernate setting (experimental): comes with Enhanced sleep, where the PC can hibernate.
            new(HibernateId, steps => steps.HibernateCanRun(steps._host.LivingRoom), steps => steps.WantsHibernate,
                steps => steps.RenderHibernate(), steps => steps.ApplyHibernate()),
            new(SleepAnimationId, steps => steps.SleepCanRun(steps._host.LivingRoom), steps => steps.WantsSleepAnimation,
                steps => steps.RenderSleepAnimation(), steps => steps.ApplySleepAnimation()),
            new(HoldShortcutsId, steps => steps.HoldSlots().Length > 0, _ => true,
                steps => steps.RenderHoldShortcuts(), steps => steps.ApplyHoldShortcuts()),
            // The Library's Emulated section is on every device. Left out once the search finds no emulator and no game.
            new(EmulatedGamesId, _ => true, steps => steps.WantsEmulatedGames,
                steps => steps.RenderEmulatedGames(), steps => steps.OpenEmulatedGames = steps._findEmulated),
            // The tile layout for Settings, or the sidebar; in setup simply the choice between the two.
            new(SettingsLayoutId, _ => true, _ => true, steps => steps.RenderSettingsLayout(), steps => steps.ApplySettingsLayout()),
            // Not a setting: the invitation to the Discord server, once, after everything that needs an answer.
            new(DiscordId, _ => true, _ => true, steps => steps.RenderDiscord(), _ => { }),
        };

        internal static Step Get(string id) => Catalogue.First(step => step.Id == id);

        private readonly IFeatureStepHost _host;
        /// <summary>Shown in first-run setup rather than after an update: nothing is "new" there.</summary>
        private readonly bool _setup;
        private readonly string _log;

        internal FeatureSteps(IFeatureStepHost host, bool setup)
        {
            _host = host;
            _setup = setup;
            _log = setup ? "[Onboarding]" : "[Update]";
        }

        // The answers, applied in Finish.
        private bool _enhancedSleep;
        private bool? _sleepAnswer;
        private bool _asksEnhancedSleep;
        private SleepAnimation _sleepAnimation;
        /// <summary>Off, standard or adaptive (HibernatePlanner).</summary>
        private string _hibernate = HibernatePlanner.Off;
        private Dictionary<string, string>? _holds;
        private bool _findEmulated;
        private bool? _findEmulatedAnswer;
        /// <summary>Settings in tiles (SettingsPlaces.HubLayout) rather than the sidebar.</summary>
        private bool _settingsHub;
        /// <summary>The update screen's dev preview: every step whatever the device.</summary>
        private bool _preview;
        /// <summary>Null until the emulator search has finished (or when it failed, which says nothing either way).</summary>
        private bool? _emulatorsFound;

        /// <summary>After the screen has finished: open "Add emulated games" over Home.</summary>
        internal bool OpenEmulatedGames { get; private set; }

        /// <summary>
        /// Start from the current settings, before the first page. <paramref name="asksEnhancedSleep"/>: the Enhanced
        /// sleep page is among the pages (see <see cref="WantsSleepAnimation"/>).
        /// </summary>
        internal void Load(ScarlettSettingsData settings, bool asksEnhancedSleep, bool preview = false)
        {
            _enhancedSleep = settings.EnhancedSleep;
            _sleepAnswer = null;
            _asksEnhancedSleep = asksEnhancedSleep;
            _sleepAnimation = SleepAnimations.FromId(settings.SleepAnimation);
            _hibernate = HibernatePlanner.ModeFor(settings.Hibernate);
            _holds = settings.HoldShortcuts;
            _findEmulated = false;
            _findEmulatedAnswer = null;
            _settingsHub = SettingsPlaces.IsHub(settings.SettingsLayout);
            _preview = preview;
            _emulatorsFound = null;
            OpenEmulatedGames = false;
        }

        internal UIElement Render(string id) => Get(id).Render(this);

        /// <summary>The heading of a step's page, with "New in this update" above it after an update.</summary>
        private StackPanel Heading(string title, string body) =>
            OnboardingPage.Heading(title, body, _setup ? null : L10n.Get("NewInThisUpdate"));

        // ── Enhanced sleep ──────────────────────────────────────────────

        /// <summary>
        /// Where Enhanced sleep can work (PowerButtonService.CanRun), for a device that may not be saved yet. Setup
        /// also shows it in a dev preview of an Ally, to be looked at in a VM; the service does nothing there.
        /// </summary>
        internal bool SleepCanRun(bool livingRoom) =>
            PowerButtonService.CanRunAs(livingRoom) || (_setup && !livingRoom && AllyModel.PreviewBoard != null);

        /// <summary>
        /// Where the Sleep rows are in the Settings layout the user has (or has just chosen on the Settings layout page),
        /// for the hints: "Settings → Quick Resume" in the sidebar, "Settings → Sleep" in the tiles (see
        /// SettingsPlaces.SleepCategoryKey).
        /// </summary>
        private string SleepSettingsPlace() =>
            SettingsPlaces.Path(L10n.Get("Settings"), L10n.Get(SettingsPlaces.SleepCategoryKey(SettingsPlaces.Layout(_settingsHub))));

        private UIElement RenderEnhancedSleep()
        {
            var page = Heading(L10n.Get("EnhancedSleep"), L10n.Get("UpdateSleepBody"));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("UpdateSleepSuspend"), L10n.Get("UpdateSleepSuspendDescription")));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("UpdateSleepDownloads"), L10n.Format("UpdateSleepDownloadsDescription", SleepSettingsPlace())));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("UpdateSleepChanges"), L10n.Get("UpdateSleepChangesDescription")));

            // As on first-run setup's Device control page: the current setting (or the answer given) is the filled button.
            bool wasOn = SettingsStore.Data.EnhancedSleep;
            bool on = _sleepAnswer ?? true;
            var turnOn = _host.AddAction(wasOn ? L10n.Get("UpdateSleepKeepOn") : L10n.Get("UpdateSleepTurnOn"), () => AnswerSleep(true), primary: on);
            var turnOff = _host.AddAction(wasOn ? L10n.Get("UpdateSleepTurnOff") : L10n.Get("NotNow"), () => AnswerSleep(false), primary: !on);
            _host.InitialFocus = on ? turnOn : turnOff;
            _host.AddBack();
            _host.SetHint(L10n.Format("UpdateSleepLater", SleepSettingsPlace()));
            return OnboardingPage.Split(page, ShellPreview.Device(SleepScreen.Preview(_sleepAnimation)));
        }

        private void AnswerSleep(bool on)
        {
            _sleepAnswer = on;
            _enhancedSleep = on;
            DebugLogger.Log($"{_log} Enhanced sleep: {(on ? "on" : "off")}");
            _host.Next();
        }

        /// <summary>
        /// The animation page counts from the start while "Turn on" is the suggested answer, so the page count doesn't
        /// grow after it; "Not now" or "Turn off" takes it out. Without the Enhanced sleep page (already offered by an
        /// earlier update), it goes by the current setting.
        /// </summary>
        internal bool WantsSleepAnimation => _sleepAnswer ?? (_enhancedSleep || _asksEnhancedSleep);

        /// <summary>As the Enhanced sleep row in Settings does it.</summary>
        private void ApplyEnhancedSleep()
        {
            var settings = SettingsStore.Data;
            if (settings.EnhancedSleep == _enhancedSleep) return;
            settings.EnhancedSleep = _enhancedSleep;
            SettingsStore.Save();
            PowerButtonService.Apply();
        }

        // ── Hibernate ───────────────────────────────────────────────────

        /// <summary>
        /// Where the Hibernate setting can be used: Enhanced sleep can run and Windows can hibernate this PC. Setup's
        /// dev preview of an Ally shows it too (a VM usually can't hibernate).
        /// </summary>
        internal bool HibernateCanRun(bool livingRoom) =>
            SleepCanRun(livingRoom) && (PowerActions.CanHibernate || (_setup && AllyModel.PreviewBoard != null));

        /// <summary>The Hibernate page comes and goes with Enhanced sleep's answer, like the animation page.</summary>
        internal bool WantsHibernate => WantsSleepAnimation;

        /// <summary>
        /// Off, Standard and Adaptive, with the selected one spelled out on the right as beside the setting's own
        /// choices. Starts on the current setting, which is Off.
        /// </summary>
        private UIElement RenderHibernate()
        {
            var page = Heading(L10n.Get("HibernateExperimental"), L10n.Get("HibernateDescription"));
            var preview = new Border
            {
                Padding = new Thickness(28), CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Center,
                BorderBrush = OnboardingPage.Outline, BorderThickness = new Thickness(1),
            };
            var list = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
            var browse = _host.Browse;
            int previewed = -1;
            void ShowPreview(string mode, int index)
            {
                _host.BrowseFocus = index;
                if (previewed == index) return;
                previewed = index;
                for (int i = 0; i < browse.Count; i++)
                    browse[i].Button.BorderBrush = i == index ? OnboardingPage.White : OnboardingPage.Outline;
                // A paragraph of text, so it is swapped straight away (no ShowPreviewSoon).
                preview.Child = ShellPage.HibernateInfo(mode);
            }

            foreach (var (mode, label) in new[]
            {
                (HibernatePlanner.Off, L10n.Get("Off")),
                (HibernatePlanner.Standard, L10n.Get("HibernateStandard")),
                (HibernatePlanner.Adaptive, L10n.Get("HibernateAdaptive")),
            })
            {
                int index = browse.Count;
                var button = _host.Choice(label, null, false, () =>
                {
                    _hibernate = mode;
                    DebugLogger.Log($"{_log} Hibernate: {mode}");
                    _host.Next();
                });
                void Browse()
                {
                    if (index < browse.Count && ReferenceEquals(browse[index].Button, button))
                        ShowPreview(mode, index);
                }
                button.GotFocus += (_, _) => Browse();
                button.PointerMoved += (_, _) => Browse();
                browse.Add((button, Browse));
                list.Children.Add(button);
            }
            page.Children.Add(list);
            int start = Math.Max(0, Array.IndexOf(HibernatePlanner.Modes, _hibernate));
            _host.InitialFocus = browse[start].Button;
            ShowPreview(_hibernate, start);
            _host.SetHint(L10n.Get("AConfirmBBack") + "   ·   " + L10n.Format("UpdateHibernateLater", SleepSettingsPlace()));
            return OnboardingPage.Split(page, preview);
        }

        /// <summary>As the Hibernate row in Settings does it.</summary>
        private void ApplyHibernate()
        {
            var settings = SettingsStore.Data;
            if (HibernatePlanner.ModeFor(settings.Hibernate) == _hibernate) return;
            settings.Hibernate = _hibernate;
            SettingsStore.Save();
            Hibernation.Apply();
        }

        // ── Sleep animation ─────────────────────────────────────────────

        /// <summary>The five animations, with the selected one playing on the right (as first-run setup's theme page).</summary>
        private UIElement RenderSleepAnimation()
        {
            var page = Heading(L10n.Get("UpdateSleepAnimationTitle"), L10n.Get("SleepAnimationDescription"));
            var preview = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center };
            var list = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
            var browse = _host.Browse;
            int previewed = -1;
            void ShowPreview(SleepAnimation animation, int index, bool now)
            {
                _host.BrowseFocus = index;
                if (previewed == index) return;
                previewed = index;
                for (int i = 0; i < browse.Count; i++)
                    browse[i].Button.BorderBrush = i == index ? OnboardingPage.White : OnboardingPage.Outline;
                void Show()
                {
                    if (_host.IsOnScreen(SleepAnimationId)) preview.Content = ShellPreview.Device(SleepScreen.Preview(animation));
                }
                if (now) preview.Content = ShellPreview.Device(SleepScreen.Preview(animation));
                else _host.ShowPreviewSoon(Show);
            }

            foreach (var animation in SleepAnimations.All)
            {
                int index = browse.Count;
                var button = _host.Choice(L10n.Get(animation.NameKey()), null, false, () =>
                {
                    _sleepAnimation = animation;
                    DebugLogger.Log($"{_log} sleep animation: {animation.Id()}");
                    _host.Next();
                });
                void Browse()
                {
                    if (index < browse.Count && ReferenceEquals(browse[index].Button, button))
                        ShowPreview(animation, index, now: false);
                }
                button.GotFocus += (_, _) => Browse();
                button.PointerMoved += (_, _) => Browse();
                browse.Add((button, Browse));
                list.Children.Add(button);
            }
            page.Children.Add(list);
            int start = Math.Max(0, SleepAnimations.All.ToList().IndexOf(_sleepAnimation));
            _host.InitialFocus = browse[start].Button;
            ShowPreview(_sleepAnimation, start, now: true);
            _host.SetHint(L10n.Get("AConfirmBBack") + "   ·   " + L10n.Format("UpdateSleepAnimationLater", SleepSettingsPlace()));
            return OnboardingPage.Split(page, preview);
        }

        private void ApplySleepAnimation() => SettingsStore.Data.SleepAnimation = _sleepAnimation.Id();

        // ── Button shortcuts (the holds) ────────────────────────────────

        internal (string Slot, string Label, string Detail)[] HoldSlots() =>
            ShellPage.HoldShortcutSlots(_host.LivingRoom, _host.ScarlettControl);

        /// <summary>
        /// Each hold this device has, with what it does; Left and Right (or A) step through the same actions as
        /// Settings → In game → Button shortcuts. Only the holds: a press keeps doing what it does (on a handheld the
        /// Command Center press is the only way into the in-game menu), and is changed in Settings. In the dev preview
        /// on a PC without the Ally's buttons, the Xbox Allys' two are shown.
        /// </summary>
        private UIElement RenderHoldShortcuts()
        {
            // "Short presses work as before" reads as after an update; setup says it without the "before".
            var page = Heading(L10n.Get("UpdateHoldTitle"), L10n.Get(_setup ? "SetupHoldBody" : "UpdateHoldBody"));
            var slots = HoldSlots();
            if (slots.Length == 0)
            {
                // Only ever seen by a developer, so not translated.
                page.Children.Add(OnboardingPage.Text("Dev preview: this PC has no Ally buttons. These are the ROG Xbox Ally's holds.", 14, OnboardingPage.Muted));
                slots = ShellPage.XboxAllyHoldSlots();
            }
            var rows = new StackPanel { Spacing = 7, Margin = new Thickness(0, 8, 0, 0) };
            Button? lastRow = null;
            foreach (var (slot, label, detail) in slots)
            {
                var value = OnboardingPage.Text(ShellPage.HoldActionName(HoldShortcuts.ActionFor(slot, _holds)), 16, strong: true);
                value.VerticalAlignment = VerticalAlignment.Center;
                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                content.Children.Add(new FontIcon { Glyph = "", FontSize = 12, Foreground = OnboardingPage.Muted });
                content.Children.Add(value);
                content.Children.Add(new FontIcon { Glyph = "", FontSize = 12, Foreground = OnboardingPage.Muted });
                var button = _host.MakeButton(content, () => Cycle(1));
                button.MinWidth = 210;
                button.HorizontalContentAlignment = HorizontalAlignment.Center;
                AutomationProperties.SetName(button, label);
                void Cycle(int direction)
                {
                    // A new map every time: the button listener reads the saved one on its own thread.
                    _holds = HoldShortcuts.With(_holds, slot, HoldShortcuts.Step(slot, _holds, direction));
                    value.Text = ShellPage.HoldActionName(HoldShortcuts.ActionFor(slot, _holds));
                }
                _host.AddCycle(button, Cycle);
                lastRow = button;
                rows.Children.Add(OnboardingPage.DetailRow(label, detail, "", button));
            }
            page.Children.Add(rows);
            // Continue has the focus: the holds already do something sensible, and A on a row changes it.
            var done = _host.AddAction(L10n.Get("Continue"), () =>
            {
                DebugLogger.Log($"{_log} hold shortcuts: {string.Join(", ", slots.Select(s => $"{s.Slot}={HoldShortcuts.ActionFor(s.Slot, _holds)}"))}");
                _host.Next();
            }, primary: true);
            _host.InitialFocus = done;
            // Down from the rows goes to Continue. Left to itself it lands on Back, which sits nearer under them.
            if (lastRow != null) lastRow.XYFocusDown = done;
            _host.AddBack();
            _host.SetHint(L10n.Get("UpdateHoldLater"));

            var icon = new FontIcon { Glyph = "", FontSize = 120, Height = 220, Foreground = OnboardingPage.Muted };
            var picture = DeviceProfile.Detected is { } device ? OnboardingPage.DeviceImage(device, 300, icon) ?? icon : icon;
            return OnboardingPage.Split(page, ShellPreview.Device(picture));
        }

        /// <summary>Replaces the saved map, never changes it in place (see ScarlettSettingsData.HoldShortcuts).</summary>
        private void ApplyHoldShortcuts() => SettingsStore.Data.HoldShortcuts = _holds;

        // ── Emulated games ──────────────────────────────────────────────

        /// <summary>Until the search has found nothing, the page counts (so the page count doesn't grow when it finishes).</summary>
        internal bool WantsEmulatedGames => _preview || _emulatorsFound != false;

        private UIElement RenderEmulatedGames()
        {
            // After setup the welcome tour comes first, and the panel waits for it (ShellPage.OpenAddEmulatedGamesAfterTour).
            bool tour = _setup && !SettingsStore.Data.WelcomeTourCompleted;
            var page = Heading(L10n.Get("UpdateEmulatedTitle"), L10n.Get(tour ? "SetupEmulatedBody" : "UpdateEmulatedBody"));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("UpdateEmulatedWhere"), L10n.Get("UpdateEmulatedWhereDescription")));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("UpdateEmulatedHow"), L10n.Get("UpdateEmulatedHowDescription")));
            bool look = _findEmulatedAnswer ?? true;
            var lookNow = _host.AddAction(L10n.Get("UpdateEmulatedLook"), () => AnswerEmulated(true), primary: look);
            var notNow = _host.AddAction(L10n.Get("NotNow"), () => AnswerEmulated(false), primary: !look);
            _host.InitialFocus = look ? lookNow : notNow;
            _host.AddBack();
            _host.SetHint(L10n.Get("UpdateEmulatedLater"));
            // The empty drawings emulated games are shown in, as in the Library.
            var drawings = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var (drawing, height) in new[] { ("snes", 150.0), ("gba", 120.0), ("case-blue", 210.0) })
                drawings.Children.Add(new Image
                {
                    Source = new BitmapImage(new Uri($"ms-appx:///Assets/Cartridges/{drawing}.png")) { DecodePixelHeight = (int)(height * 2) },
                    Height = height, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
                });
            return OnboardingPage.Split(page, ShellPreview.Device(new Viewbox { Child = drawings, StretchDirection = StretchDirection.DownOnly }, padding: 24));
        }

        private void AnswerEmulated(bool look)
        {
            _findEmulatedAnswer = look;
            _findEmulated = look;
            DebugLogger.Log($"{_log} emulated games: {(look ? "look now" : "not now")}");
            _host.Next();
        }

        /// <summary>
        /// The search "Add emulated games" runs, started when the screen opens. Its result is kept, so the panel opens
        /// on it if asked for; when it finds no emulator and no game, the step is left out. Call on the UI thread.
        /// </summary>
        internal void LookForEmulators()
        {
            var ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            _ = EmulatedLibrary.ScanAsync().ContinueWith(task =>
            {
                bool? found = task.IsCompletedSuccessfully ? task.Result.Emulators.Count > 0 || task.Result.Games.Count > 0 : null;
                ui.TryEnqueue(() =>
                {
                    _emulatorsFound = found;
                    if (found == false) DebugLogger.Log($"{_log} no emulators or emulated games on this device: leaving that step out");
                    _host.PagesChanged();
                });
            }, TaskScheduler.Default);
        }

        // ── Settings layout ─────────────────────────────────────────────

        /// <summary>
        /// The sidebar or the tiles, with a drawing of the selected one on the right (as on the Settings layout row).
        /// After an update the tiles are what is new; in setup it is a plain choice. The current layout is selected.
        /// </summary>
        private UIElement RenderSettingsLayout()
        {
            var page = Heading(L10n.Get(_setup ? "SetupSettingsLayoutTitle" : "UpdateSettingsLayoutTitle"),
                L10n.Get(_setup ? "SetupSettingsLayoutBody" : "UpdateSettingsLayoutBody"));
            var preview = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center };
            var list = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
            var browse = _host.Browse;
            int previewed = -1;
            void ShowPreview(bool hub, int index)
            {
                _host.BrowseFocus = index;
                if (previewed == index) return;
                previewed = index;
                for (int i = 0; i < browse.Count; i++)
                    browse[i].Button.BorderBrush = i == index ? OnboardingPage.White : OnboardingPage.Outline;
                // Only a few rectangles, so it is swapped straight away (no ShowPreviewSoon).
                preview.Content = ShellPreview.Device(new Viewbox { Child = SettingsHub.Schematic(hub), Stretch = Stretch.Uniform, MaxHeight = 300 }, padding: 24);
            }

            foreach (var (hub, label, detail) in new[]
            {
                (false, L10n.Get("Sidebar"), L10n.Get("SettingsLayoutSidebarDescription")),
                (true, L10n.Get("Tiles"), L10n.Get("SettingsLayoutTilesDescription")),
            })
            {
                int index = browse.Count;
                var button = _host.Choice(label, detail, false, () =>
                {
                    _settingsHub = hub;
                    DebugLogger.Log($"{_log} Settings layout: {SettingsPlaces.Layout(hub)}");
                    _host.Next();
                });
                void Browse()
                {
                    if (index < browse.Count && ReferenceEquals(browse[index].Button, button))
                        ShowPreview(hub, index);
                }
                button.GotFocus += (_, _) => Browse();
                button.PointerMoved += (_, _) => Browse();
                browse.Add((button, Browse));
                list.Children.Add(button);
            }
            page.Children.Add(list);
            int start = _settingsHub ? 1 : 0;
            _host.InitialFocus = browse[start].Button;
            ShowPreview(_settingsHub, start);
            var place = SettingsPlaces.Path(L10n.Get("Settings"), L10n.Get("System"), L10n.Get("SettingsLayout"));
            _host.SetHint(L10n.Get("AConfirmBBack") + "   ·   " + L10n.Format("SettingsLayoutLater", place));
            return OnboardingPage.Split(page, preview);
        }

        /// <summary>As the Settings layout row does it.</summary>
        private void ApplySettingsLayout() => ShellPage.SaveSettingsLayout(_settingsHub);

        // ── Discord ─────────────────────────────────────────────────────

        /// <summary>The invitation (see <see cref="DiscordInvite"/>). Nothing to answer: scan it, open it here, or go on.</summary>
        private UIElement RenderDiscord()
        {
            var page = DiscordInvite.Words();
            _host.AddAction(L10n.Get(_host.OnLastPage ? "GoToHome" : "Continue"), _host.Next, primary: true);
            _host.AddAction(L10n.Get("OpenOnThisPC"), () => _ = OpenDiscordAsync());
            _host.AddBack();
            _host.SetHint(L10n.Get("DiscordLater"));
            return OnboardingPage.Split(page, ShellPreview.Device(DiscordInvite.Code(), padding: 24));
        }

        private async Task OpenDiscordAsync()
        {
            if (await DiscordInvite.OpenAsync()) return;
            if (_host.IsOnScreen(DiscordId)) _host.SetHint(L10n.Format("DiscordCouldntOpen", DiscordInvite.ShortLink));
        }
    }
}
