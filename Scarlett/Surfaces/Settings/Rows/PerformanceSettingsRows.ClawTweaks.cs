using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Services;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;

namespace Scarlett.Surfaces
{
    internal sealed partial class PerformanceSettingsRows
    {
        private PadRow[] ClawTweaksRows() => ClawExModel.Current ?
        [
            PadRow.Section("Claw Tweaks · experimental"),
            new PadRow
            {
                Label = "Claw Tweaks device controls",
                Glyph = "\uE945",
                Detail = "Use the official Claw Tweaks backend for TDP, fan curves, Intel graphics, FPS limiting, gyro, M1/M2, RGB, charge limiting, and per-game profiles. Scarlett stays your launcher. Its own hardware writer and frame limiter cannot run alongside it.",
                Value = () => ClawTweaksIntegration.Busy ? "Working…" : ClawTweaksIntegration.Running ? "Open · running"
                    : ClawTweaksIntegration.Installed ? "Open" : "Install",
                Busy = () => ClawTweaksIntegration.Busy,
                Blocked = () => ClawTweaksIntegration.Busy ? "Claw Tweaks setup is already running." : null,
                Invoke = () => Host.Confirm(PanelSide.Full,
                    "Use Claw Tweaks as the independent device controller? Scarlett will release its hardware helper and turn off its own FPS limiter first. If needed, the original verified Claw Tweaks installer will open; complete its setup and approve any drivers yourself. This does not uninstall MSI Center M.",
                    ClawTweaksIntegration.Installed ? "Open Claw Tweaks" : "Install Claw Tweaks", StartClawTweaks),
            },
            new PadRow
            {
                Label = "MSI front button setup",
                Glyph = "\uE765",
                Detail = "In Claw Tweaks → Controller → Front Buttons, choose a custom keyboard shortcut for the front MSI/CLAW button: Ctrl + Shift + M opens Scarlett's quick access. Keep Claw Tweaks' own QAM on the other button or a double press. Use its setup to hide MSI Center M. The binding is set inside Claw Tweaks rather than rewriting its private configuration.",
                Fact = true,
                Value = () => "Ctrl + Shift + M",
            },
        ] : [];

        private async void StartClawTweaks()
        {
            string? error = await ClawTweaksIntegration.InstallOrOpenAsync();
            if (error != null) Host.ShowToast(error, NoticeKind.Error);
            Settings.Rebuild();
        }
    }
}
