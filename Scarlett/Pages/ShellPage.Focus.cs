using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Models;
using Scarlett.Services;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Pages
{
    // Controller focus outside the main content: header icons, the Home buttons and the left-hand rails.
    // LB/RB still switch tabs; the tab names themselves are never focused.
    public sealed partial class ShellPage
    {
        private enum Zone { Content, Header, Hero, Rail, Strip }

        private Zone _zone = Zone.Content;
        private int _zoneIndex;
        private List<FrameworkElement> _libRailRows = new();
        private List<FrameworkElement> _storeRailRows = new();

        private static readonly SolidColorBrush RingBrush = new(Colors.White);
        private static readonly SolidColorBrush NoRing = new(Colors.Transparent);

        private List<Border> HeaderItems() =>
            new[] { DownloadIndicator, HeaderSettings, HeaderPower }.Where(b => b.Visibility == Visibility.Visible).ToList();

        private void SetZone(Zone zone, int index = 0)
        {
            _zone = zone;
            _zoneIndex = index;
            if (zone == Zone.Strip) _heroFromStrip = true;
            else if (zone == Zone.Content) _heroFromStrip = false;
            RefreshFocusVisuals();
            if (_tab == Tab.Home) { UpdateHero(); LayoutHomeRow(); } // the focused tile grows only while the row has focus
            UpdateFooter();
            UiSound.Play(ElementSoundKind.Focus);
        }

        private void RefreshFocusVisuals()
        {
            var header = HeaderItems();
            if (_zone == Zone.Header) _zoneIndex = System.Math.Clamp(_zoneIndex, 0, header.Count - 1);
            foreach (var b in new[] { DownloadIndicator, HeaderSettings, HeaderPower })
                b.BorderBrush = _zone == Zone.Header && header.IndexOf(b) == _zoneIndex ? RingBrush : NoRing;

            PlayButton.BorderBrush = _zone == Zone.Hero && _zoneIndex == 0 ? new SolidColorBrush(ColorHelper.FromArgb(255, 0x10, 0x7C, 0x10)) : NoRing;
            OptionsButton.BorderBrush = _zone == Zone.Hero && _zoneIndex == 1 ? RingBrush : NoRing;

            for (int i = 0; i < _libRailRows.Count; i++)
                if (_libRailRows[i] is Grid libraryRow)
                    libraryRow.BorderBrush = _zone == Zone.Rail && _tab == Tab.Library && i == _libRailIndex
                        ? Appearance.Brush(ThemeRole.Focus, 0xFFFFFFFF) : NoRing;
            for (int i = 0; i < _storeRailRows.Count; i++)
                SetRing(_storeRailRows[i], _zone == Zone.Rail && _tab == Tab.Store && i == _storeIndex);

            RefreshStripRing();
            // One cursor: while a search box has it, the page's own highlight steps aside.
            bool onSearch = _zone == Zone.Content && CursorOnSearch;
            LibrarySearch.Selected = onSearch && _tab == Tab.Library;
            GamePassSearch.Selected = onSearch && _tab == Tab.GamePass;
            StoreSearchFrame.BorderBrush = onSearch && _tab == Tab.Store ? RingBrush : NoRing;
            bool content = _zone == Zone.Content && !onSearch;
            RowRing.Opacity = content ? 1 : 0;
            LibGrid.SetRingVisible(content);
            GpShelves.SetRingVisible(content);
            GpSearchResults.SetRingVisible(content);
            StoreShelves.SetRingVisible(content);
            RefreshFriendsFocus();
            if (InDownloads) UpdateDownloadRows();
        }

        private static void SetRing(FrameworkElement el, bool on)
        {
            if (el is Grid g) g.BorderBrush = on ? RingBrush : NoRing;
            else if (el is Border b) b.BorderBrush = on ? RingBrush : NoRing;
        }

        /// <summary>Handles input while focus is outside the content. Returns true if used.</summary>
        private bool ZoneInput(PadButton b)
        {
            switch (_zone)
            {
                case Zone.Header:
                {
                    var items = HeaderItems();
                    switch (b)
                    {
                        case PadButton.Left when _zoneIndex > 0: SetZone(Zone.Header, _zoneIndex - 1); break;
                        case PadButton.Right when _zoneIndex < items.Count - 1: SetZone(Zone.Header, _zoneIndex + 1); break;
                        case PadButton.Down or PadButton.B: SetZone(_tab == Tab.Home && HeroGame != null ? Zone.Hero : Zone.Content); break;
                        case PadButton.A:
                            var target = items[_zoneIndex];
                            SetZone(Zone.Content);
                            if (target == DownloadIndicator) ShowDownloads();
                            else if (target == HeaderSettings) OpenSettings();
                            else OpenSystem();
                            break;
                    }
                    return true;
                }
                case Zone.Hero:
                    switch (b)
                    {
                        case PadButton.Left when _zoneIndex > 0: SetZone(Zone.Hero, 0); break;
                        case PadButton.Right when _zoneIndex == 0 && OptionsButton.Visibility == Visibility.Visible: SetZone(Zone.Hero, 1); break;
                        case PadButton.Right when DockLayout && StripVisible: SetZone(Zone.Strip, _qrIndex); break; // to the panel
                        case PadButton.Up: SetZone(Zone.Header, HeaderItems().Count - 1); break;
                        case PadButton.Down when StripVisible && !DockLayout: SetZone(Zone.Strip, _qrIndex); break;
                        case PadButton.Down or PadButton.B: SetZone(Zone.Content); break;
                        case PadButton.Y when HeroGame is Scarlett.Models.Game closing:
                            CloseGameWithWarning(closing); break;
                        case PadButton.A:
                            if (_zoneIndex != 0) OpenOptions();
                            else if (HeroGame is Scarlett.Models.Game hg) _ = PlayByStateAsync(hg);
                            else ShowTab(Tab.Library);
                            break;
                    }
                    return true;
                case Zone.Strip:
                    return StripInput(b);
                case Zone.Rail:
                {
                    bool lib = _tab == Tab.Library;
                    int count = lib ? _libRail.Count : Stores.Length;
                    int index = lib ? _libRailIndex : _storeIndex;
                    switch (b)
                    {
                        case PadButton.Up when index > 0: SelectRail(lib, index - 1); break;
                        case PadButton.Up: SetZone(Zone.Header, HeaderItems().Count - 1); break;
                        case PadButton.Down when index < count - 1: SelectRail(lib, index + 1); break;
                        case PadButton.A when lib && index >= 0 && index < count && _libRail[index].Category:
                            ToggleLibraryCategory(); break;
                        case PadButton.Right or PadButton.A: SetZone(Zone.Content); break;
                        case PadButton.B: SetZone(Zone.Content); ShowTab(Tab.Home); break;
                    }
                    return true;
                }
            }
            return false;
        }

        private void SelectRail(bool library, int index)
        {
            if (library) SelectLibRail(index);
            else { _storeIndex = index; ShowStore(); }
            RefreshFocusVisuals();
            UiSound.Play(ElementSoundKind.Focus);
        }

        /// <summary>Called when content can't move further: hop to the rail (left) or header (up).</summary>
        private void LeaveContent(PadButton b, bool hasRail)
        {
            if (b == PadButton.Left && hasRail) SetZone(Zone.Rail);
            else if (b == PadButton.Up) SetZone(Zone.Header, HeaderItems().Count - 1);
        }
    }
}
