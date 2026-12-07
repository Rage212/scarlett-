using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Sleep;
using System;
using System.Linq;

namespace Scarlett.Pages
{
    // Settings → Quick Resume → Sleep (the hub: its own Sleep tile).
    public sealed partial class ShellPage
    {
        /// <summary>
        /// Settings: the sleep animation previews show "Entering download mode" instead of "Going to sleep" (both screens
        /// use the chosen animation). Flipped with Y on the Enhanced sleep and Sleep animation rows; reset when Settings opens.
        /// </summary>
        private bool _sleepPreviewDownload;

        /// <summary>The Sleep rows, only where Scarlett can take over the power button (a ROG Ally as a handheld).</summary>
        /// <param name="header">Start with a "Sleep" section heading (not wanted where Sleep is a category of its own).</param>
        private PadRow[] SleepSettingsRows(bool header = true)
        {
            if (!PowerButtonService.CanRun) return Array.Empty<PadRow>();
            var d = SettingsStore.Data;
            var engine = new PadRow { Label = "Sleep engine", Detail = "The original engine remains the default. The new power-button engine adds animations, hibernation and automatic download mode; restarting Scarlett is required.",
                Options = new[] { "Original", "New (experimental)" }, Selected = () => d.UpstreamSleepEngine ? 1 : 0,
                Choose = i => { if (d.UpstreamSleepEngine == (i == 1)) return; Confirm(PanelSide.Full, "Change sleep engine and restart Scarlett?", "Restart Scarlett", () => { d.UpstreamSleepEngine = i == 1; SettingsStore.Save(); App.RestartApp(); }); } };
            if (!SleepEngineMode.Upstream)
            {
                PadRow[] legacy = [engine, new() { Label = L10n.Get("EnhancedSleep"), IsOn = () => d.EnhancedSleep, Adjust = _ => { d.EnhancedSleep = !d.EnhancedSleep; SettingsStore.Save(); EnhancedSleepService.OnSettingChanged(); } }];
                return header ? [PadRow.Section(L10n.Get("Sleep")), .. legacy] : legacy;
            }
            var rows = new PadRow[]
            {
                engine,
                new() { Label = L10n.Get("EnhancedSleep"), Glyph = "",
                    Detail = L10n.Get("EnhancedSleepDescription"),
                    IsOn = () => d.EnhancedSleep,
                    Adjust = _ => { d.EnhancedSleep = !d.EnhancedSleep; SettingsStore.Save(); PowerButtonService.Apply(); Hibernation.Apply(); },
                    Preview = () => SleepPreview(SleepAnimations.FromId(d.SleepAnimation)),
                    ExtraLabel = SleepPreviewSwitchLabel, ExtraAction = SwitchSleepPreview },
                new() { Label = L10n.Get("DownloadMode"), Glyph = "", Indent = true,
                    Detail = L10n.Get("DownloadModeDescription"),
                    Blocked = () => d.EnhancedSleep ? null : L10n.Format("UsedWhen0IsOn", L10n.Get("EnhancedSleep")),
                    Options = new[] { L10n.Get("DownloadModeOn"), L10n.Get("DownloadModeOnlyOnCharger"), L10n.Get("DownloadModeOff") },
                    Selected = () => Array.IndexOf(SleepModeDecision.DownloadModes, SleepModeDecision.DownloadModeFor(d.DownloadMode)),
                    Choose = i => { d.DownloadMode = SleepModeDecision.DownloadModes[i]; SettingsStore.Save(); } },
                new() { Label = L10n.Get("HibernateExperimental"), Glyph = "\uE708", Indent = true,
                    Detail = L10n.Get("HibernateDescription"),
                    Blocked = () => !d.EnhancedSleep ? L10n.Format("UsedWhen0IsOn", L10n.Get("EnhancedSleep"))
                        : !Hibernation.Available ? L10n.Get("HibernateUnavailable") : null,
                    Note = () => Hibernation.AdaptiveMinutesNow is int minutes ? L10n.Format("HibernateAdaptiveNow0", minutes) : null,
                    Options = new[] { L10n.Get("Off"), L10n.Get("HibernateStandard"), L10n.Get("HibernateAdaptive") },
                    Selected = () => Array.IndexOf(HibernatePlanner.Modes, HibernatePlanner.ModeFor(d.Hibernate)),
                    Choose = i => { d.Hibernate = HibernatePlanner.Modes[i]; SettingsStore.Save(); Hibernation.Apply(); },
                    Preview = HibernateChoicesInfo,
                    PreviewOption = i => HibernateInfo(HibernatePlanner.Modes[i]) },
                new() { Label = L10n.Get("HibernateBudget"), Glyph = "\uE83F", Indent = true,
                    Detail = L10n.Get("HibernateBudgetDescription"),
                    Blocked = () => d.EnhancedSleep && Hibernation.Available && HibernatePlanner.ModeFor(d.Hibernate) == HibernatePlanner.Adaptive
                        ? null : L10n.Format("UsedWith0", L10n.Get("HibernateAdaptive")),
                    Note = () => Hibernation.AdaptiveMinutesNow is int minutes ? L10n.Format("HibernateAdaptiveNow0", minutes) : null,
                    Options = HibernatePlanner.Budgets.Select(budget => L10n.Format("BatteryPercent", budget.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture))).ToArray(),
                    Selected = () => Array.IndexOf(HibernatePlanner.Budgets, HibernatePlanner.BudgetFor(d.HibernateBudget)),
                    Choose = i => { d.HibernateBudget = HibernatePlanner.Budgets[i]; SettingsStore.Save(); Hibernation.Apply(); } },
                new() { Label = L10n.Get("SleepAnimation"), Glyph = "", Indent = true,
                    PreviewDetail = L10n.Get("SleepAnimationDescription"),
                    Note = () => d.EnhancedSleep ? null : L10n.Format("UsedWhen0IsOn", L10n.Get("EnhancedSleep")),
                    Options = SleepAnimations.All.Select(animation => L10n.Get(animation.NameKey())).ToArray(),
                    Selected = () => IndexOf(SleepAnimations.FromId(d.SleepAnimation)),
                    Choose = i => { d.SleepAnimation = SleepAnimations.All[i].Id(); SettingsStore.Save(); },
                    Preview = () => SleepPreview(SleepAnimations.FromId(d.SleepAnimation)),
                    PreviewOption = i => SleepPreview(SleepAnimations.All[i]),
                    ExtraLabel = SleepPreviewSwitchLabel, ExtraAction = SwitchSleepPreview },
            };
            if (!header) return rows;
            return [PadRow.Section(L10n.Get("Sleep")), .. rows];

            static int IndexOf(SleepAnimation animation)
            {
                for (int i = 0; i < SleepAnimations.All.Count; i++) if (SleepAnimations.All[i] == animation) return i;
                return 0;
            }
        }

        /// <summary>Settings → Sleep summary: "Enhanced sleep off", or "Enhanced sleep on · Lights out".</summary>
        private static string SleepSummary()
        {
            var d = SettingsStore.Data;
            return d.EnhancedSleep
                ? L10n.Format("EnhancedSleepOn0", L10n.Get(SleepAnimations.FromId(d.SleepAnimation).NameKey()))
                : L10n.Get("EnhancedSleepOff");
        }

        /// <summary>
        /// One Hibernate choice spelled out: beside its option on the setting's choices page, and on the Hibernate page
        /// of setup and the update screen (FeatureSteps).
        /// </summary>
        internal static UIElement HibernateInfo(string mode) => new TextBlock
        {
            Text = L10n.Get(HibernateWhatKey(mode)), FontSize = 16, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Colors.White),
        };

        private static string HibernateWhatKey(string mode) => mode switch
        {
            HibernatePlanner.Standard => "HibernateStandardWhat",
            HibernatePlanner.Adaptive => "HibernateAdaptiveWhat",
            _ => "HibernateOffWhat",
        };

        /// <summary>Beside the Hibernate row itself, under its description: what Standard and Adaptive each do, by name.</summary>
        private static UIElement HibernateChoicesInfo()
        {
            var panel = new StackPanel { Spacing = 12 };
            foreach (var (mode, name) in new[] { (HibernatePlanner.Standard, "HibernateStandard"), (HibernatePlanner.Adaptive, "HibernateAdaptive") })
            {
                var text = new TextBlock { FontSize = 15, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Colors.White) };
                text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = L10n.Get(name), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                text.Inlines.Add(new Microsoft.UI.Xaml.Documents.LineBreak());
                text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = L10n.Get(HibernateWhatKey(mode)) });
                panel.Children.Add(text);
            }
            return panel;
        }

        private string SleepPreviewSwitchLabel() => L10n.Get(_sleepPreviewDownload ? "ShowSleep" : "ShowDownloadMode");

        private void SwitchSleepPreview() => _sleepPreviewDownload = !_sleepPreviewDownload;

        /// <summary>The real sleep screen playing this animation, in the variant chosen with Y, with a line saying which it is.</summary>
        private UIElement SleepPreview(SleepAnimation animation) => new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock
                {
                    Text = L10n.Get(_sleepPreviewDownload ? "PreviewDownloadMode" : "PreviewGoingToSleep"),
                    FontSize = 14, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Colors.White),
                },
                SleepScreen.Preview(animation, _sleepPreviewDownload),
            },
        };
    }
}
