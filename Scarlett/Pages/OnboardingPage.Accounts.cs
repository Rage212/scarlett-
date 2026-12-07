using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using System;
using System.Linq;
using System.Threading.Tasks;
using Step = Scarlett.Services.SetupFlow.Step;

namespace Scarlett.Pages
{
    public sealed partial class OnboardingPage
    {
        private enum AccountPage { List, Steam, Epic, EpicWeb, EpicCode }
        private AccountPage _accountPage;
        private bool _epicLinked;
        internal bool EpicLinked => _epicLinked;

        private UIElement RenderAccounts() => _accountPage switch
        {
            AccountPage.Steam => RenderSteamAccount(),
            AccountPage.Epic => RenderEpicAccount(),
            AccountPage.EpicWeb => RenderEpicWeb(),
            AccountPage.EpicCode => RenderEpicCode(),
            _ => RenderAccountList(),
        };

        private UIElement RenderAccountList()
        {
            var page = Heading(L10n.Get("BringInYourGames"), L10n.Get("SignAddMoreGamesActivityInstalled"));
            bool steamLinked = SettingsStore.Data.LinkedSteamId != null;
            page.Children.Add(DetailRow(L10n.Get("Steam"), L10n.Get("LinkPublicSteamProfileFriendsActivity"), "\uE77B",
                steamLinked ? Text(L10n.Get("Linked"), 14, Muted) : MakeButton(L10n.Get("SignInToSteam"), () => ShowAccount(AccountPage.Steam))));

            var epic = MakeButton(L10n.Get("SignInToEpic"), () => ShowAccount(AccountPage.Epic));
            epic.Visibility = _epicLinked ? Visibility.Collapsed : Visibility.Visible;
            var epicStatus = Text(L10n.Get("Linked"), 14, Muted);
            epicStatus.Visibility = _epicLinked ? Visibility.Visible : Visibility.Collapsed;
            var epicAction = new Grid { Children = { epic, epicStatus } };
            page.Children.Add(DetailRow(L10n.Get("EpicGames"), L10n.Get("SeeAndInstallTheGamesYouOwn"), "\uE7FC", epicAction));
            if (!_epicLinked) _ = CheckEpicAccountAsync(epic, epicStatus);

            page.Children.Add(DetailRow(L10n.Get("XboxAndGamePass"), L10n.Get("UsesTheAccountSignedInToTheXboxApp"), "\uE713",
                Text(DetectXboxApp() ? L10n.Get("XboxAppDetected") : L10n.Get("XboxAppNotDetected"), 14, Muted)));
            AddAction(L10n.Get("Continue"), Next, primary: true);
            AddBack();
            return page;
        }

        private static bool DetectXboxApp()
        {
            try
            {
                return new Windows.Management.Deployment.PackageManager().FindPackagesForUser(string.Empty)
                    .Any(package => package.Id.Name == "Microsoft.GamingApp");
            }
            catch { return false; }
        }

        private async Task CheckEpicAccountAsync(Button signIn, TextBlock status)
        {
            try
            {
                if (!await Legendary.IsSignedInAsync()) return;
                _epicLinked = true;
                if (signIn.FocusState != FocusState.Unfocused)
                    DispatcherQueue.TryEnqueue(() => Actions.Children.OfType<Button>().FirstOrDefault()?.Focus(FocusState.Programmatic));
                signIn.Visibility = Visibility.Collapsed;
                status.Visibility = Visibility.Visible;
            }
            catch (Exception ex) { DebugLogger.Log($"[Epic] onboarding status check failed: {ex.GetType().Name}"); }
        }

        private UIElement RenderSteamAccount()
        {
            var page = Heading(L10n.Get("SignInToSteam"), L10n.Get("SignOnSteamPageBelowLink"));
            var web = AccountSignIn.SteamBrowser(steamId =>
            {
                if (!IsShowingAccount(AccountPage.Steam)) return;
                if (steamId != null)
                {
                    SettingsStore.Data.LinkedSteamId = steamId;
                    SettingsStore.Save();
                }
                ShowAccount(AccountPage.List);
                Hint.Text = steamId == null ? L10n.Get("SteamSignInCouldntBeVerified") : L10n.Get("SteamAccountLinked");
            });
            web.Height = 435;
            page.Children.Add(web);
            AddAction(L10n.Get("BackToAccounts"), Back);
            Hint.Text = L10n.Get("UseTouchMouseKeyboardSignOn");
            return page;
        }

        // Epic: the launcher's sign-in is the easy path (nothing to type); Epic's own page inside Scarlett is the backup,
        // and a browser plus a pasted code is the last resort (for sign-in methods that refuse embedded pages, like Google).
        private UIElement RenderEpicAccount()
        {
            var page = Heading(L10n.Get("SignInToEpicGames"), L10n.Get("ChooseHowToConnectYourEpicAccount"));
            bool launcher = Legendary.LauncherSignInFound;
            var options = new StackPanel { Spacing = 10, Margin = new Thickness(0, 10, 0, 0), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };

            var recommended = Choice(L10n.Get("UseTheEpicGamesLauncher"),
                launcher
                    ? L10n.Get("EpicLauncherSignedInDescription")
                    : L10n.Get("EpicLauncherNotSignedInDescription"),
                false,
                () => LinkEpicAsync(Legendary.TryImportLauncherLoginAsync,
                    L10n.Get("EpicLauncherSignInNotFoundUseWebsite")),
                badge: L10n.Get("Recommended"));
            options.Children.Add(recommended);
            options.Children.Add(Choice(L10n.Get("SignInOnEpicsWebsite"),
                L10n.Get("SignWithEpicEmailPasswordOn"),
                false, () => ShowAccount(AccountPage.EpicWeb)));
            page.Children.Add(options);
            _initialFocus = recommended;

            AddAction(L10n.Get("BackToAccounts"), Back);
            Hint.Text = launcher ? L10n.Get("EpicLauncherSignInFound") : "";
            return page;
        }

        private UIElement RenderEpicWeb()
        {
            var page = Heading(L10n.Get("SignInOnEpicsWebsite"), L10n.Get("SignOnEpicPageBelowScarlett"));
            Microsoft.UI.Xaml.Controls.WebView2? web = null;
            web = AccountSignIn.EpicBrowser(code =>
            {
                if (!IsShowingAccount(AccountPage.EpicWeb)) return;
                LinkEpicAsync(() => Legendary.SignInWithCodeAsync(code),
                    L10n.Get("EpicDidntAcceptTheSignIn"), from: AccountPage.EpicWeb,
                    failed: () => AccountSignIn.RestartEpicBrowser(web!));
            });
            web.Height = 435;
            page.Children.Add(web);
            AddAction(L10n.Get("Back"), Back);
            AddAction(L10n.Get("UseABrowserInstead"), () => ShowAccount(AccountPage.EpicCode));
            Hint.Text = L10n.Get("UseTouchMouseKeyboardSignOn2");
            return page;
        }

        private UIElement RenderEpicCode()
        {
            var page = Heading(L10n.Get("SignInWithABrowser"), L10n.Get("SignMethodsEpicPageWonAllow"));
            var codeBox = new PasswordBox
            {
                Header = L10n.Get("EpicAuthorizationCode"),
                PlaceholderText = L10n.Get("PasteTheCodeFromEpic"),
                PasswordRevealMode = PasswordRevealMode.Hidden,
                MaxWidth = 540,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            codeBox.Unloaded += (_, _) => codeBox.Password = "";
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 6, 0, 0) };
            buttons.Children.Add(MakeButton(L10n.Get("OpenEpicSignInInBrowser"), async () =>
            {
                try { if (await Windows.System.Launcher.LaunchUriAsync(new Uri(Legendary.LoginUrl))) return; }
                catch { }
                if (IsShowingAccount(AccountPage.EpicCode)) Hint.Text = L10n.Get("CouldntOpenTheEpicSignInPage");
            }));
            page.Children.Add(buttons);
            page.Children.Add(codeBox);
            AddAction(L10n.Get("PasteCodeAndSignIn"), () => LinkEpicAsync(async () =>
            {
                var code = await AccountSignIn.ReadEpicCodeAsync(codeBox.Password);
                codeBox.Password = "";
                return await Legendary.SignInWithCodeAsync(code);
            }, L10n.Get("EpicCouldntAcceptTheCode"), from: AccountPage.EpicCode), primary: true);
            AddAction(L10n.Get("Back"), Back);
            return page;
        }

        private async void LinkEpicAsync(Func<Task<bool>> signIn, string failure, AccountPage from = AccountPage.Epic, Action? failed = null)
        {
            if (_busy) return;
            _busy = true;
            foreach (var button in _actions.Keys) button.IsEnabled = false;
            Hint.Text = L10n.Get("ConnectingToEpicGames");
            try
            {
                _epicLinked = await signIn();
                if (!_epicLinked)
                {
                    Hint.Text = failure;
                    if (IsShowingAccount(from)) failed?.Invoke();
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Epic] onboarding sign-in failed: {ex.GetType().Name}");
                Hint.Text = L10n.Get("CouldntConnectToEpicGamesTryAgain");
                if (IsShowingAccount(from)) failed?.Invoke();
            }
            finally
            {
                _busy = false;
                foreach (var button in _actions.Keys) button.IsEnabled = true;
            }

            if (_epicLinked && IsShowingAccount(from))
            {
                ShowAccount(AccountPage.List);
                Hint.Text = L10n.Get("EpicGamesAccountLinked");
            }
        }

        private bool IsShowingAccount(AccountPage account) => Visibility == Visibility.Visible
            && _step == Step.Accounts && _accountPage == account;

        private void ShowAccount(AccountPage account)
        {
            _accountPage = account;
            Render();
        }
    }
}
