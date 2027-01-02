using System;

namespace Scarlett.Theming
{
    internal static class GlassTint
    {
        internal const int Default = 50;
        internal static int Clamp(int value) => Math.Clamp(value, 0, 100);
        internal static int Step(int value, int direction) => Clamp(Clamp(value) + 5 * Math.Sign(direction));

        // Preserve the original material at 50. Keep a contrast floor over bright artwork.
        internal static double Opacity(int value, double original)
        {
            double t = Clamp(value) / 50.0;
            return t <= 1 ? original + (1 - original) * (1 - t) : original * (1 - .65 * (t - 1));
        }

        internal static int Alpha(int value, int original) =>
            (int)Math.Round(255 * Opacity(value, original / 255.0));
    }
}
