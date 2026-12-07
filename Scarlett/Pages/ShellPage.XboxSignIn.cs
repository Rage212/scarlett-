using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Threading;

namespace Scarlett.Pages
{
    public sealed partial class ShellPage
    {
        /// <summary>Xbox sign-in with a code entered on another device, so it works with a controller.</summary>
        private async void OpenXboxSignIn()
        {
            if (ActiveSettings is not { } settings) return;
            if (XboxFriends.SignedIn)
            {
                Confirm(PanelSide.Right, L10n.Get("SignOutXboxXboxFriendsLeave"), L10n.Get("SignOut"), () =>
                {
                    XboxFriends.SignOut();
                    settings.Refresh();
                    _nextFriendsRefresh = DateTimeOffset.MinValue;
                    _ = RefreshFriendsAsync();
                });
                return;
            }

            var panel = new PadPanel(PanelSide.Full, "Xbox", L10n.Get("SignInToXbox"));
            panel.List.Visibility = Visibility.Collapsed;
            var body = new StackPanel { Spacing = 18, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var step = new TextBlock { Text = L10n.Get("GettingASignInCode"), FontSize = 18, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            var code = new TextBlock { FontSize = 48, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, IsTextSelectionEnabled = true, CharacterSpacing = 200 };
            var note = new TextBlock
            {
                Text = L10n.Get("ScarlettUsesXboxSignOnlyShow"),
                FontSize = 13, Foreground = (Microsoft.UI.Xaml.Media.Brush)Resources["Muted"], TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            };
            body.Children.Add(step);
            var phone = new Image { Width = 140, Height = 140, HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
            body.Children.Add(phone);
            body.Children.Add(code);
            body.Children.Add(note);
            panel.Extra = body;
            var cts = new CancellationTokenSource();
            panel.Closed += () => cts.Cancel();
            PushSettingsPage(panel, L10n.Get("SignInToXbox"), wide: true);

            try
            {
                var device = await XboxFriends.StartSignInAsync();
                step.Text = L10n.Format("OnYourPhoneOrAnotherDeviceGoTo0", device.VerificationUri.Replace("https://", ""));
                code.Text = device.UserCode;
                if (Uri.TryCreate(device.VerificationUri, UriKind.Absolute, out var link) && link.Scheme == "https")
                {
                    try { await ShowPhoneCodeAsync(phone, link); phone.Visibility = Visibility.Visible; }
                    catch (Exception ex) { DebugLogger.Log($"[Xbox] QR code: {ex.GetType().Name}"); }
                }
                bool ok = await XboxFriends.FinishSignInAsync(device, cts.Token);
                if (ActiveSettings != settings || settings.ActivePage != panel) return;
                panel.Back?.Invoke();
                settings.Refresh();
                if (!ok) { ShowToast(L10n.Get("XboxSignInDidntFinishTryAgain")); return; }
                ShowToast(XboxFriends.Gamertag is string tag ? L10n.Format("SignedInToXboxAs0", tag) : L10n.Get("SignedInToXbox"));
                _nextFriendsRefresh = DateTimeOffset.MinValue;
                _ = RefreshFriendsAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Xbox] sign-in failed: {ex.GetType().Name} {ex.Message}");
                step.Text = L10n.Get("CouldnReachMicrosoftSignCheckConnection");
                code.Text = "";
            }
        }
    }
}
