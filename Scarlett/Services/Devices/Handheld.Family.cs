using Scarlett.Services.Power;

namespace Scarlett.Services.Devices
{
    /// <summary>The kinds of handheld Scarlett tells apart. Generic: any other PC, or a handheld it doesn't know.</summary>
    internal enum HandheldFamily { Generic, Ally, LegionGo, LegionGoS, ClawEx }

    // Which family the detected models make: kept apart from Handheld.cs, which builds the capabilities (and so needs
    // the hardware code), so the tests can check it on its own.
    internal static partial class Handheld
    {
        /// <summary>
        /// The family for the models detected. An Ally wins over a Legion Go if both somehow match, as power control
        /// decides (PowerService tries AllyPower first). The Legion Go and Go 2 share their detachable controllers;
        /// the Go S has built-in ones.
        /// </summary>
        internal static HandheldFamily FamilyFor(AllyModel? ally, LegionModel? legion) =>
            ally != null ? HandheldFamily.Ally
            : legion?.Controller switch
            {
                LegionControllerKind.Detachable => HandheldFamily.LegionGo,
                LegionControllerKind.BuiltIn => HandheldFamily.LegionGoS,
                _ => HandheldFamily.Generic,
            };
    }
}
