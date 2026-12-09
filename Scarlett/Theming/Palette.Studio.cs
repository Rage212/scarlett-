using Windows.UI;

namespace Scarlett.Theming
{
    public static partial class Palette
    {
        internal static void ApplyStudio(StudioProfile? profile, Color accent, Color muted, Color dim, Color focus)
        {
            var background = Rgb(profile?.Background ?? 0x0A0A0A);
            var surface = Rgb(profile?.Surface ?? 0x1C1C1C);
            if (profile?.Accent is uint colour)
            {
                accent = Rgb(colour);
                muted = Mix(accent, background, 0.12);
                dim = Mix(accent, background, 0.36);
                if (Appearance.Highlight == AccentHighlight) focus = accent;
            }
            if (profile?.Focus is uint ring) focus = Rgb(ring);

            if (Background.Equals(background) && Surface.Equals(surface) && Accent.Equals(accent) &&
                AccentMuted.Equals(muted) && AccentDim.Equals(dim) && FocusRing.Equals(focus)) return;
            Background = background;
            BackgroundPlain = Surface = surface;
            Accent = accent;
            AccentMuted = muted;
            AccentDim = dim;
            FocusRing = focus;
            Changed?.Invoke();
        }
    }
}
