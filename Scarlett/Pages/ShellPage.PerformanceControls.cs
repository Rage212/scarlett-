using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Power;
using System.Linq;
using System.Text.Json.Nodes;

namespace Scarlett.Pages
{
    // Settings → Performance → Power: CPU boost and fan mode, through the same commands as the in-game menu and the
    // Command Center widget. Like the power limits, they're Scarlett's only while it controls performance.
    public sealed partial class ShellPage
    {
        private static string? NeedsPerformanceControl() => PowerService.ScarlettControl ? null : L10n.Get("NeedsScarlettPerformanceControl");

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
                    ShowToast(L10n.Get("CpuBoostNotChanged"));
            },
        };

        private static PadRow FanModeRow() => new()
        {
            Label = L10n.Get("FanMode"), Glyph = "",
            Detail = L10n.Get("FanModeDescription"),
            Blocked = NeedsPerformanceControl,
            Options = FanProfiles.Choices.Select(choice => L10n.Get(choice.Key)).ToArray(),
            Selected = () => System.Array.FindIndex(FanProfiles.Choices, choice => choice.Id == FanProfiles.Normalize(SettingsStore.Data.FanMode)),
            Choose = i => CommandCenterBridge.Run(new JsonObject { ["t"] = "fanMode", ["v"] = FanProfiles.Choices[i].Id }),
        };
    }
}
