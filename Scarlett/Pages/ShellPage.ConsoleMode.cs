using Scarlett.Controls;
using Scarlett.Services;
using System;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    public sealed partial class ShellPage
    {
        private bool _changingWakeSignIn;

        private void OpenConsoleMode()
        {
            var panel = new PadPanel(PanelSide.Full, "", L10n.Get("ConsoleModeSignIn"), 460, settingsRows: true);
            panel.List.SetRows(new PadRow[]
            {
                new() { Label = L10n.Get("ConsoleSkipLock"), Glyph = "\uE72E",
                    Detail = L10n.Get("ConsoleSkipLockDetail"),
                    Value = () => L10n.Get(ConsoleSignIn.HasWakeBackup ? "ConsoleWakeManaged" : "Off"),
                    Invoke = () =>
                    {
                        if (_changingWakeSignIn) return;
                        if (ConsoleSignIn.HasWakeBackup) ChangeWakeSignIn(enable: false);
                        else Confirm(PanelSide.Full, L10n.Get("ConsoleWakeWarning"), L10n.Get("ConsoleEnable"), () => ChangeWakeSignIn(enable: true));
                    } },
                new() { Label = L10n.Get("ConsoleWindowsSignIn"), Glyph = "\uE713",
                    Detail = L10n.Get("ConsoleWindowsSignInDetail"),
                    Invoke = () => Confirm(PanelSide.Full, L10n.Get("ConsoleWakeWarning"), L10n.Get("ConsoleOpenWindows"), () => _ = OpenUriAsync(ConsoleSignIn.SettingsUri)) },
                new() { Label = L10n.Get("ConsoleStartupSignIn"), Glyph = "\uE7E8",
                    Detail = L10n.Get("ConsoleStartupDetail"),
                    Value = () => L10n.Get(ConsoleSignIn.StartupSignIn switch { true => "On", false => "Off", _ => "ConsoleUnknown" }),
                    Invoke = () =>
                    {
                        if (ConsoleSignIn.StartupSignIn == true)
                            Confirm(PanelSide.Full, L10n.Get("ConsoleStartupDisable"), L10n.Get("ConsoleOpenAutologon"), () => _ = OpenUriAsync(ConsoleSignIn.AutologonUri));
                        else
                            Confirm(PanelSide.Full, L10n.Get("ConsoleStartupWarning"), L10n.Get("ConsoleOpenAutologon"), () => _ = OpenUriAsync(ConsoleSignIn.AutologonUri));
                    } },
            });
            PushSettingsPage(panel, L10n.Get("ConsoleModeSignIn"));
        }

        private async void ChangeWakeSignIn(bool enable)
        {
            if (_changingWakeSignIn) return;
            _changingWakeSignIn = true;
            bool success = false;
            try
            {
                success = await Task.Run(() => enable ? ConsoleSignIn.EnableWake() : ConsoleSignIn.RestoreWake());
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[ConsoleMode] wake sign-in update failed: {ex.Message}");
            }
            finally { _changingWakeSignIn = false; }

            ActiveSettings?.Refresh();
            ShowToast(L10n.Get(success
                ? (enable ? "ConsoleWakeApplied" : "ConsoleWakeRestored")
                : (ConsoleSignIn.HasWakeBackup ? "ConsoleWakeRestoreFailed" : "ConsoleWakeUnavailable")), ms: 5500);
        }
    }
}
