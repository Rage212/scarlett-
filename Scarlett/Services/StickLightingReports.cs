using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// The lighting of the rings around an Ally's sticks, as chosen in Settings → System. Saved as plain numbers and ids
    /// rather than enums, so a value a later version adds never stops older settings from loading. Null in the settings
    /// until the user changes one of the lighting rows: until then Scarlett never writes the lights.
    /// </summary>
    public sealed class StickLighting
    {
        public bool On { get; set; } = true;
        /// <summary>Low, Medium, High: 1 to 3 (how each is shown: <see cref="StickLightingReports.LookFor"/>).</summary>
        public int Brightness { get; set; } = StickLightingReports.MaxLevel;
        /// <summary>An id from <see cref="StickLightingReports.Palette"/>.</summary>
        public string Colour { get; set; } = StickLightingReports.DefaultColour;
        /// <summary>An id from <see cref="StickLightingReports.Effects"/>.</summary>
        public string Effect { get; set; } = StickLightingReports.Static;

        public StickLighting Copy() => new() { On = On, Brightness = Brightness, Colour = Colour, Effect = Effect };
    }

    /// <summary>One colour of the short palette Settings offers.</summary>
    public readonly record struct StickColour(string Id, byte R, byte G, byte B);

    /// <summary>
    /// The reports that set an Ally's stick lighting: ASUS's Aura commands, as feature reports to the controller chip.
    /// Free of Windows calls so it can be tested.
    /// <list type="bullet">
    /// <item>"ASUS Tech.Inc.": the greeting the chip expects before Aura commands.</item>
    /// <item>0xB3 zone effect R G B speed direction: the effect, for zone 0 (both rings). Effects 0 static, 1 breathing,
    /// 2 colour cycle, 3 rainbow; speed 0xE1 / 0xEB / 0xF5 (slow / normal / fast), 0 on static. Bytes 9 to 12 (a second
    /// colour for breathing) are left 0: a single colour that breathes to dark.</item>
    /// <item>0xB5: show what was sent ("set"). 0xB4: keep it ("apply"), which may be a write to the chip's own memory, so
    /// it is sent only when the effect changes, after 0xB5 (the other way round the chip flashes its previous effect).</item>
    /// <item>0xBA 0xC5 0xC4 level: the chip's own brightness, 0 (dark) to 3.</item>
    /// </list>
    /// <para>Brightness. The chip's level command was not seen to change anything on a ROG Xbox Ally X when sent with
    /// report id 0x5A (the id every other report here uses, and the one the colour and effect visibly take with), and
    /// the tools for the Ally don't rely on it for a single colour: G-Helper scales the colour down at its lower levels
    /// besides sending the level, and Handheld Daemon and the newer Linux driver keep the chip's level fixed and scale
    /// the colour. So a colour effect (static, breathing) is dimmed here by scaling its colour (<see cref="LevelPercent"/>),
    /// with the chip's level at its maximum so the two don't multiply. Colour cycle and rainbow pick their own colours,
    /// so only the chip's level can dim them: the level chosen goes to the chip for those.</para>
    /// <para>The level is sent two ways, as the sources disagree on the report id: with 0x5A to the configuration
    /// collection (Handheld Daemon, the first Linux driver), before the effect; and with 0x5D, ASUS's Aura report id on
    /// its laptops, to whichever of the controller's collections takes it (G-Helper and the newer Linux driver, which
    /// greet the chip on 0x5D first), after the effect so nothing sent with it can reset it. A chip that ignores one of
    /// them gets the other; one that honours both gets the same level twice.</para>
    /// <para>The protocol as documented by the Linux drivers and tools for the Ally (hid-asus, hid-asus-ally, Handheld
    /// Daemon) and G-Helper. The chip's power-state mask (0xD1 0x09: lit at boot, awake, asleep, shut down) is left
    /// alone: on the newer Allys it also holds the Xbox button's light, and Armoury Crate's choice there stays.</para>
    /// </summary>
    internal static class StickLightingReports
    {
        public const int Length = 64;
        /// <summary>The configuration collection's report id: the mapping's, and the lighting's on every Ally tool.</summary>
        public const byte ReportId = 0x5A;
        /// <summary>ASUS's Aura report id, which G-Helper and the newer Linux driver send the brightness level with.</summary>
        public const byte AuraReportId = 0x5D;
        private const byte CmdEffect = 0xB3, CmdApply = 0xB4, CmdSet = 0xB5, CmdBrightness = 0xBA;
        private const byte ZoneAll = 0x00, SpeedNormal = 0xEB;

        public const int MaxLevel = 3;

        /// <summary>
        /// How much of the colour each level keeps (index: level 0 to 3), for the effects that use a colour. LEDs look
        /// brighter than their power (the eye's response is closer to a cube root than linear), so the steps are uneven:
        /// 15% and 45% look about a third and two thirds of the way up, where 33% and 66% would look nearly as bright as
        /// full. Not lower than 15%: the dimmest channel of a mixed colour (orange's green) must not round to off.
        /// </summary>
        public static readonly int[] LevelPercent = { 0, 15, 45, 100 };
        public const string Static = "static", Breathing = "breathing", ColourCycle = "colour-cycle", Rainbow = "rainbow";

        /// <summary>The effects in the order Settings lists them, with the chip's number for each.</summary>
        public static readonly (string Id, byte Code)[] Effects =
        {
            (Static, 0x00), (Breathing, 0x01), (ColourCycle, 0x02), (Rainbow, 0x03),
        };

        public const string DefaultColour = "white";

        /// <summary>
        /// Full-strength colours: the rings mix them from red, green and blue LEDs, so in-between shades lean towards the
        /// strongest LED. Orange and pink are taken lower in green and blue for that reason.
        /// </summary>
        public static readonly StickColour[] Palette =
        {
            new("red", 255, 0, 0), new("orange", 255, 64, 0), new("yellow", 255, 180, 0), new("green", 0, 255, 0),
            new("cyan", 0, 255, 255), new("blue", 0, 0, 255), new("purple", 128, 0, 255), new("pink", 255, 0, 96),
            new("white", 255, 255, 255),
        };

        /// <summary>A palette colour by id; an unknown id is white.</summary>
        public static StickColour ColourOf(string? id)
        {
            foreach (var colour in Palette) if (colour.Id == id) return colour;
            return Palette[^1];
        }

        public static int ColourIndex(string? id) => Array.FindIndex(Palette, colour => colour.Id == ColourOf(id).Id);

        /// <summary>An effect's place in <see cref="Effects"/>; an unknown id is static.</summary>
        public static int EffectIndex(string? id) => Math.Max(0, Array.FindIndex(Effects, effect => effect.Id == id));

        /// <summary>Colour cycle and rainbow run through the colours themselves: the chosen colour isn't used.</summary>
        public static bool UsesColour(string? effect) => Effects[EffectIndex(effect)].Code is 0x00 or 0x01;

        public static int Level(StickLighting lighting) => Math.Clamp(lighting.Brightness, 1, MaxLevel);

        /// <summary>A colour at a level: each channel scaled by <see cref="LevelPercent"/>, rounded.</summary>
        public static StickColour Scaled(StickColour colour, int level)
        {
            int percent = LevelPercent[Math.Clamp(level, 0, MaxLevel)];
            byte Scale(byte channel) => (byte)((channel * percent + 50) / 100);
            return new StickColour(colour.Id, Scale(colour.R), Scale(colour.G), Scale(colour.B));
        }

        /// <summary>
        /// What the rings are to show, as sent: the chip's effect number, the colour bytes (already dimmed) and the
        /// chip's own brightness level.
        /// </summary>
        public readonly record struct Look(byte Effect, byte R, byte G, byte B, byte Level)
        {
            public static readonly Look Dark = new(0x00, 0, 0, 0, 0);
        }

        /// <summary>
        /// The look for these settings. Static and breathing: the colour scaled to the level, the chip at its maximum
        /// (see the class notes). Colour cycle and rainbow: no colour (they ignore it), the chip at the chosen level.
        /// Off, or <paramref name="dark"/> (download mode's screen-off), is static black at level 0: some animated
        /// effects keep running at level 0, so the effect goes to static too.
        /// </summary>
        public static Look LookFor(StickLighting lighting, bool dark)
        {
            if (dark || !lighting.On) return Look.Dark;
            var effect = Effects[EffectIndex(lighting.Effect)];
            int level = Level(lighting);
            if (!UsesColour(effect.Id)) return new Look(effect.Code, 0, 0, 0, (byte)level);
            var colour = Scaled(ColourOf(lighting.Colour), level);
            return new Look(effect.Code, colour.R, colour.G, colour.B, MaxLevel);
        }

        /// <summary>
        /// The reports for a look, in the order they are sent: on 0x5A the greeting, the level, the effect, set, and
        /// apply when <paramref name="apply"/> (the effect differs from the one last kept); then on 0x5D the greeting
        /// and the level again (see the class notes).
        /// </summary>
        public static IReadOnlyList<byte[]> Reports(Look look, bool apply)
        {
            var reports = new List<byte[]> { Greeting(), Brightness(look.Level), Effect(look), Report(ReportId, CmdSet) };
            if (apply) reports.Add(Report(ReportId, CmdApply));
            reports.Add(Greeting(AuraReportId));
            reports.Add(Brightness(look.Level, AuraReportId));
            return reports;
        }

        /// <summary>Whether a report is the apply (0xB4) on 0x5A: whether the effect was kept.</summary>
        public static bool IsApply(byte[] report) => report.Length > 1 && report[0] == ReportId && report[1] == CmdApply;

        /// <summary>The first bytes of a report in hex ("5A BA C5 C4 03 00 …"), for the log.</summary>
        public static string Describe(byte[] report, int count = 10) =>
            report.Length == 0 ? "(empty)" : BitConverter.ToString(report, 0, Math.Min(count, report.Length)).Replace('-', ' ');

        /// <summary>The report id then "ASUS Tech.Inc." in ASCII.</summary>
        public static byte[] Greeting(byte reportId = ReportId)
        {
            var buf = new byte[Length];
            buf[0] = reportId;
            const string text = "ASUS Tech.Inc.";
            for (int i = 0; i < text.Length; i++) buf[1 + i] = (byte)text[i];
            return buf;
        }

        public static byte[] Brightness(int level, byte reportId = ReportId) =>
            Report(reportId, CmdBrightness, 0xC5, 0xC4, (byte)Math.Clamp(level, 0, MaxLevel));

        public static byte[] Effect(Look look) =>
            Report(ReportId, CmdEffect, ZoneAll, look.Effect, look.R, look.G, look.B, look.Effect == 0x00 ? (byte)0 : SpeedNormal, 0x00);

        private static byte[] Report(byte reportId, params byte[] body)
        {
            var buf = new byte[Length];
            buf[0] = reportId;
            body.CopyTo(buf, 1);
            return buf;
        }
    }
}
