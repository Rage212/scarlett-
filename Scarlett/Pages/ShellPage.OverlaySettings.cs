using Scarlett.Controls;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Pages
{
    /// <summary>Settings → Overlay and Settings → Graphics: the detailed options behind the Command Center tiles.</summary>
    public sealed partial class ShellPage
    {
        private static string Step((string Id, string Label)[] list, string current, int dir)
        {
            int i = Math.Max(0, Array.FindIndex(list, x => x.Id == current));
            return list[(i + (dir < 0 ? list.Length - 1 : 1)) % list.Length].Id;
        }

        private IReadOnlyList<PadRow> OverlaySettingsRows()
        {
            var d = SettingsStore.Data;
            void Changed() { SettingsStore.Save(); OverlayService.Changed(); }
            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("Style"), Glyph = "",
                    Detail = L10n.Get("StyleDescription"),
                    Value = () => OverlayService.Styles.Label(d.OverlayStyle),
                    Adjust = dir => { d.OverlayStyle = Step(OverlayService.Styles, d.OverlayStyle, dir); Changed(); } },
                new() { Label = L10n.Get("Position"), Glyph = "",
                    Value = () => OverlayService.Positions.Label(d.OverlayPos),
                    Adjust = dir => { d.OverlayPos = Step(OverlayService.Positions, d.OverlayPos, dir); Changed(); } },
                new() { Label = L10n.Get("Size"), Glyph = "",
                    Value = () => OverlayService.Sizes.Label(d.OverlaySize),
                    Adjust = dir => { d.OverlaySize = Step(OverlayService.Sizes, d.OverlaySize, dir); Changed(); } },
                new() { Label = "HUD opacity",
                    Value = () => $"{Math.Clamp(d.OverlayOpacity, 30, 100)}%",
                    Adjust = dir => { d.OverlayOpacity = Math.Clamp(d.OverlayOpacity + 10 * dir, 30, 100); Changed(); } },
                PadRow.Section(L10n.Get("WhatEachStyleShows")),
            };
            foreach (var (id, label) in OverlayService.Styles.Where(s => s.Id != "off"))
            {
                rows.Add(new()
                {
                    Label = label, Glyph = "", OpensPage = true,
                    Detail = L10n.Format("ChooseWhatThe0OverlayShows", label.ToLowerInvariant()),
                    Value = () => Summary(OverlayService.ItemsFor(id)),
                    Invoke = () => OpenOverlayItemsPage(id, label),
                });
            }
            return rows;

            static string Summary(List<string> items) =>
                items.Count == 0 ? "Nothing" : items.Count <= 3
                    ? string.Join(", ", items.Select(i => OverlayService.Catalog.Label(i)))
                    : $"{items.Count} items";
        }

        private void OpenOverlayItemsPage(string style, string label)
        {
            var panel = new PadPanel(PanelSide.Full, L10n.Get("Overlay"), label, settingsRows: true);
            panel.List.SetRows(OverlayService.Catalog.Select(item => new PadRow
            {
                Label = item.Label,
                Glyph = "",
                Detail = item.Id == "temp" ? "Adds temperatures next to CPU and GPU." : null,
                Value = () => OverlayService.ItemsFor(style).Contains(item.Id) ? "On" : "Off",
                Adjust = _ => OverlayService.Toggle(style, item.Id),
            }).ToList());
            PushSettingsPage(panel, label, $"What the {label.ToLowerInvariant()} overlay shows, in this order.");
        }

        private IReadOnlyList<PadRow> GraphicsSettingsRows()
        {
            string OnOff(AmdGraphics.Feature f) => !f.Supported ? "Not available" : f.On ? "On" : "Off";
            string Amount(AmdGraphics.Feature f) => !f.Supported || !f.On || f.Max <= f.Min ? "—" : $"{100 * (f.Sharpness - f.Min) / (f.Max - f.Min)}%";
            int Nudge(AmdGraphics.Feature f, int dir) => Math.Clamp(f.Sharpness + dir * Math.Max(1, (f.Max - f.Min) / 10), f.Min, f.Max);
            void Report(string? error) { if (error != null) ShowToast(error); }

            return new List<PadRow>
            {
                PadRow.Section(L10n.Get("AMDRadeon")),
                new() { Label = "Frame-rate limiter (experimental)", Glyph = "\uE9D9",
                    Detail = "Global AMD driver limit for supported games and GPUs. Separate from Auto TDP. Changes may require restarting the game.",
                    Value = () => { var f = AmdGraphics.ReadFrameLimit(); return !f.Supported ? "Not available" : f.Enabled ? "On" : "Off"; },
                    Adjust = _ => { var f = AmdGraphics.ReadFrameLimit(); Report(f.Supported ? AmdGraphics.SetFrameLimit(!f.Enabled, null) : "Frame-rate target control is not available on this graphics driver."); } },
                new() { Label = "Maximum FPS", Glyph = "\uE9D9",
                    Detail = "Uses the range and increment reported by the AMD driver.",
                    Value = () => { var f = AmdGraphics.ReadFrameLimit(); return f.Supported ? $"{f.Fps} FPS" : "Not available"; },
                    Adjust = dir => { var f = AmdGraphics.ReadFrameLimit(); if (f.Supported) Report(AmdGraphics.SetFrameLimit(null, f.Fps + Math.Sign(dir) * f.Step)); } },
                new() { Label = L10n.Get("FSRRadeonSuperResolution"), Glyph = "",
                    Detail = L10n.Get("FSRRadeonSuperResolutionDescription"),
                    Value = () => OnOff(AmdGraphics.Read().Fsr),
                    Adjust = _ => Report(AmdGraphics.SetFsr(!AmdGraphics.Read().Fsr.On, null)) },
                new() { Label = L10n.Get("FSRSharpness"), Glyph = "",
                    Value = () => Amount(AmdGraphics.Read().Fsr),
                    Adjust = dir => { var f = AmdGraphics.Read().Fsr; if (f.On) Report(AmdGraphics.SetFsr(null, Nudge(f, dir))); } },
                new() { Label = L10n.Get("FrameGenerationAFMF"), Glyph = "",
                    Detail = L10n.Get("FrameGenerationAFMFDescription"),
                    Value = () => OnOff(AmdGraphics.Read().FrameGen),
                    Adjust = _ => Report(AmdGraphics.SetFrameGen(!AmdGraphics.Read().FrameGen.On)) },
                new() { Label = L10n.Get("ImageSharpening"), Glyph = "",
                    Detail = L10n.Get("ImageSharpeningDescription"),
                    Value = () => OnOff(AmdGraphics.Read().Sharpening),
                    Adjust = _ => Report(AmdGraphics.SetSharpening(!AmdGraphics.Read().Sharpening.On, null)) },
                new() { Label = L10n.Get("SharpeningAmount"), Glyph = "",
                    Value = () => Amount(AmdGraphics.Read().Sharpening),
                    Adjust = dir => { var f = AmdGraphics.Read().Sharpening; if (f.On) Report(AmdGraphics.SetSharpening(null, Nudge(f, dir))); } },
            };
        }
    }
}
