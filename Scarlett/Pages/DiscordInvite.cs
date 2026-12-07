using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Services;
using System;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    /// <summary>
    /// The invitation to Scarlett's Discord server. Shown once at the end of first-run setup and once by the
    /// "Scarlett updated" screen to people who had Scarlett before it; Settings → Updates and about keeps it afterwards.
    /// The link is drawn as a code for a phone, because joining in a browser with a controller is awkward.
    /// </summary>
    internal static class DiscordInvite
    {
        internal const string Link = "https://discord.gg/aXgXAAMtWu";

        /// <summary>The link as people type it.</summary>
        internal static string ShortLink => Link.Replace("https://", "");

        /// <summary>The page's words: what the server is for.</summary>
        internal static StackPanel Words()
        {
            var page = OnboardingPage.Heading(L10n.Get("DiscordTitle"), L10n.Get("DiscordBody"));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("DiscordFeedback"), L10n.Get("DiscordFeedbackDescription")));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("DiscordHelp"), L10n.Get("DiscordHelpDescription")));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("DiscordReleases"), L10n.Get("DiscordReleasesDescription")));
            return page;
        }

        /// <summary>The link as a code to scan, with the link written under it for when the code can't be drawn.</summary>
        internal static FrameworkElement Code(double size = 190)
        {
            var image = new Image { Width = size, Height = size };
            AutomationProperties.SetName(image, L10n.Get("DiscordScan"));
            var column = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            column.Children.Add(new Border
            {
                Background = OnboardingPage.Paint(0xFF, 0xFF, 0xFF, 0xFF), CornerRadius = new CornerRadius(12), Padding = new Thickness(8),
                HorizontalAlignment = HorizontalAlignment.Center, Child = image,
            });
            var scan = OnboardingPage.Text(L10n.Get("DiscordScan"), 15, strong: true);
            scan.HorizontalAlignment = HorizontalAlignment.Center;
            scan.Margin = new Thickness(0, 6, 0, 0);
            column.Children.Add(scan);
            var link = OnboardingPage.Text(ShortLink, 14, OnboardingPage.Paint(0xFF, 0xC0, 0xC9, 0xC3));
            link.HorizontalAlignment = HorizontalAlignment.Center;
            column.Children.Add(link);
            Draw(image);
            return column;
        }

        private static async void Draw(Image image)
        {
            try { await ShellPage.ShowPhoneCodeAsync(image, new Uri(Link)); }
            catch (Exception ex) { DebugLogger.Log($"[Discord] QR code: {ex.GetType().Name}"); }
        }

        /// <summary>Opens the invitation in the browser on this device. False when Windows couldn't.</summary>
        internal static async Task<bool> OpenAsync()
        {
            try
            {
                bool opened = await Windows.System.Launcher.LaunchUriAsync(new Uri(Link));
                DebugLogger.Log($"[Discord] invitation {(opened ? "opened in the browser" : "not opened: Windows refused")}");
                return opened;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Discord] invitation not opened: {ex.Message}");
                return false;
            }
        }
    }
}
