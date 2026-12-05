using Scarlett.Models;

namespace Scarlett.Services
{
    internal static class AppearanceResources
    {
        // Keep Original Scarlett's per-surface defaults while other colourways share the semantic tokens.
        internal static readonly (string Key, ThemeRole Role, uint Original)[] Entries =
        {
            ("AppearanceBackgroundCC000000", ThemeRole.Background, 0xCC000000),
            ("AppearanceBackgroundE6000000", ThemeRole.Background, 0xE6000000),
            ("AppearanceBackgroundE6141716", ThemeRole.Background, 0xE6141716),
            ("AppearanceBackgroundFF0D0F0E", ThemeRole.Background, 0xFF0D0F0E),
            ("AppearanceCardFF2A2E31", ThemeRole.Card, 0xFF2A2E31),
            ("AppearanceFocusFFFFFFFF", ThemeRole.Focus, 0xFFFFFFFF),
            ("AppearancePanelF2181B1A", ThemeRole.Panel, 0xF2181B1A),
            ("AppearancePanelF5141917", ThemeRole.Panel, 0xF5141917),
            ("AppearancePanelFF16181A", ThemeRole.Panel, 0xFF16181A),
            ("AppearancePanelFF1A1B1E", ThemeRole.Panel, 0xFF1A1B1E),
            ("AppearanceTextFF9AA39D", ThemeRole.Text, 0xFF9AA39D),
            ("AppearanceTextFFA9B7AE", ThemeRole.Text, 0xFFA9B7AE),
            ("AppearanceTextFFC3CCC6", ThemeRole.Text, 0xFFC3CCC6),
            ("AppearanceTextFFC9CFCB", ThemeRole.Text, 0xFFC9CFCB),
            ("AppearanceTextFFCCD3CE", ThemeRole.Text, 0xFFCCD3CE),
            ("AppearanceTextFFDCDCDC", ThemeRole.Text, 0xFFDCDCDC),
            ("AppearanceTextFFDEE5DF", ThemeRole.Text, 0xFFDEE5DF),
            ("AppearanceTextFFE4E4E4", ThemeRole.Text, 0xFFE4E4E4),
            ("AppearanceTextFFE6E6E6", ThemeRole.Text, 0xFFE6E6E6),
            ("AppearanceTextFFE7E7E7", ThemeRole.Text, 0xFFE7E7E7),
            ("AppearanceTextFFFFFFFF", ThemeRole.Text, 0xFFFFFFFF),
        };
    }
}
