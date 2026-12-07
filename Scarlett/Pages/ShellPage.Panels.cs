using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;

namespace Scarlett.Pages
{
    // Panels: game options (≡), System (View), Settings, add pickers, text entry, confirmations.
    public sealed partial class ShellPage
    {
        private readonly List<PadPanel> _panels = new();
        private (PadPanel Panel, CoverGrid Grid)? _catalogBehindGame;

        // ── Panel stack ─────────────────────────────────────────────────

        private void Push(PadPanel p, Grid? host = null)
        {
            p.Back ??= Pop;
            (host ?? PanelHost).Children.Add(p);
            _panels.Add(p);
            Scrim.Opacity = 1;
            Scrim.IsHitTestVisible = true;
            DispatcherQueue.TryEnqueue(p.Show); // after it's in the tree, so the slide-in animates
            UiSound.Play(ElementSoundKind.Show);
        }

        private void Pop()
        {
            if (_panels.Count == 0) return;
            var p = _panels[^1];
            _panels.RemoveAt(_panels.Count - 1);
            p.Hide();
            _ = RemoveLater(p);
            if (_panels.Count == 0)
            {
                Scrim.Opacity = 0;
                Scrim.IsHitTestVisible = false;
                if (_menuOpen) GameMenuOverlay.Focus(FocusState.Programmatic);
                else Focus(FocusState.Programmatic);
            }
            UiSound.Play(ElementSoundKind.Hide);
        }

        private void UpdatePanelScrim()
        {
            bool hasPanel = _panels.Count > 0;
            Scrim.Opacity = hasPanel ? 1 : 0;
            Scrim.IsHitTestVisible = hasPanel;
        }

        private void OpenCatalogGrid<T>(string eyebrow, string title, IEnumerable<CoverItem> items, Action<T> open)
        {
            var grid = new CoverGrid();
            grid.SetColumns(6, 150, 232);
            grid.SetRetroList(SettingsStore.Data.BladesLayout);
            grid.SetItems(items, L10n.Get("NothingHere"));
            var panel = new PadPanel(PanelSide.Full, eyebrow, title);
            // Give the scroll viewer the space between the header and the footer.
            panel.SetBody(grid);
            panel.ExtraInput = button => button != PadButton.B && grid.Handle(button);
            panel.SetHints(("A", L10n.Get("Open")), ("B", L10n.Get("Back")));
            grid.Activated += item =>
            {
                if (item.Tag is not T game || _panels.Count == 0 || _panels[^1] != panel) return;
                _panels.RemoveAt(_panels.Count - 1);
                // Keep the grid laid out so Back can reveal the same scroll offset, covers and selection.
                _catalogBehindGame = (panel, grid);
                panel.IsHitTestVisible = false;
                panel.Opacity = 0;
                grid.SetActive(false, keepArtwork: true);
                CloseAllPanels();
                UpdatePanelScrim();
                Focus(FocusState.Programmatic);
                open(game);
            };
            Push(panel);
            Focus(FocusState.Programmatic);
        }

        private void FinishCatalogGame(bool goBack)
        {
            if (_catalogBehindGame is not { } catalog) return;
            _catalogBehindGame = null;
            if (!goBack)
            {
                PanelHost.Children.Remove(catalog.Panel);
                return;
            }

            _panels.Add(catalog.Panel);
            UpdatePanelScrim();
            catalog.Panel.Show();
            catalog.Grid.SetActive(true);
            Focus(FocusState.Programmatic);
        }

        private async Task RemoveLater(PadPanel p)
        {
            await Task.Delay(300);
            if (p.Parent is Grid host) host.Children.Remove(p);
        }

        private void CloseAllPanels()
        {
            while (_panels.Count > 0) Pop();
        }

        private void PanelInput(PadButton b)
        {
            var top = _panels[^1];
            if (top.Handle(b)) return;
            if (b is PadButton.B or PadButton.Menu or PadButton.View) Pop();
        }

        private void Confirm(PanelSide side, string question, string yes, Action action)
        {
            bool inSettings = ActiveSettings != null;
            var p = new PadPanel(side, "Are you sure?", question, 360, settingsRows: inSettings);
            p.List.SetRows(new[]
            {
                new PadRow { Label = yes, Glyph = "", Invoke = () =>
                    {
                        if (inSettings) p.Back?.Invoke();
                        else CloseAllPanels();
                        action();
                    } },
                new PadRow { Label = L10n.Get("Cancel"), Glyph = "", Invoke = () => p.Back?.Invoke() },
            }, inSettings ? 1 : 0);
            PushSettingsPage(p, L10n.Get("Confirm"), question);
        }

        // ── ≡ Game options (game-specific only) ─────────────────────────


        private void OpenOptions()
        {
            object? focused = (object?)_launchGame ?? CurrentVersionItem ?? _product?.Cheapest?.Item ?? _tab switch
            {
                Tab.Home => HeroGame,
                Tab.Library => InDownloads ? FocusedJob?.Item : LibGrid.Current?.Tag is LibraryEntry le ? (object?)le.Primary ?? le.Owned.FirstOrDefault() : LibGrid.Current?.Tag,
                Tab.GamePass => GpShelves.Current is StoreItem gpi && !gpi.Id.StartsWith("gpall:") ? gpi : null,
                Tab.Store => StoreShelves.Current is StoreItem si && _storeGames.TryGetValue(si.Id, out var sg) ? sg.Cheapest?.Item : null,
                _ => null,
            };
            var rows = new List<PadRow>();
            if (_tab == Tab.Library && !InDownloads && LibGrid.Current?.Tag is LibraryEntry libraryGame)
                AddLibraryOrganizeRows(rows, libraryGame);
            string title;
            if (focused is Game g)
            {
                title = g.Name;
                rows.Add(new PadRow { Label = g.IsApp ? "Open" : "Play", Glyph = "", Invoke = () => { CloseAllPanels(); if (_launchGame == g) ConfirmLaunch(); else OpenLaunch(g); } });
                if (PowerService.Supported && !g.IsApp)
                    rows.Add(new PadRow
                    {
                        Label = PowerService.ScarlettControl ? "Power limits" : "Performance mode",
                        Detail = L10n.Get("OnBatteryPluggedAppliedAutomaticallyWhile"),
                        Glyph = "\uE945",
                        Value = () => PowerService.Summary(g),
                        Invoke = () => OpenGamePower(g),
                    });
                if (!g.IsApp) // apps get no game art
                    rows.Add(new PadRow { Label = L10n.Get("ChangeArtwork"), Detail = L10n.Get("PickCoverTileBannerOrLogo"), Glyph = "\uEB9F", Invoke = () => OpenArtMenu(g) });
                if (GameLaunchOptions.Supports(g) || GameLaunchOptions.Get(g) != null)
                    rows.Add(new PadRow
                    {
                        Label = L10n.Get("LaunchOptions"),
                        Detail = L10n.Get("LaunchOptionsDescription"),
                        Glyph = "\uE756",
                        Value = () => GameLaunchOptions.Get(g) ?? L10n.Get("UseDefault"),
                        Invoke = () => EditLaunchOptions(g),
                    });
                rows.Add(new PadRow
                {
                    Label = L10n.Get("Rename"),
                    Detail = GameNames.IsRenamed(g) ? "Store name: " + (g.StoreName ?? g.Name) : "Choose the name Scarlett shows",
                    Glyph = "\uE8AC",
                    Invoke = () => OpenRename(g),
                });
                bool isHidden = LibraryService.IsHidden(g);
                rows.Add(new PadRow
                {
                    Label = isHidden ? "Show in library" : "Hide",
                    Detail = isHidden ? "Back on Home and in the Library" : "Hides it from Home and the Library. It stays under Library → Hidden.",
                    Glyph = isHidden ? "\uE7B3" : "\uED1A",
                    Invoke = () => SetHidden(g, !isHidden),
                });
                if (!g.IsApp && PlayStats.AchievementSummary(g) is { } earned)
                    rows.Add(new PadRow { Label = L10n.Get("Achievements"), Detail = L10n.Format("AchievementsSummary", earned.Unlocked, earned.Total), Glyph = "\uE734", Invoke = () => OpenAchievements(g) });
                if (!g.IsApp)
                    rows.Add(new PadRow { Label = L10n.Get("RefreshArtwork"), Detail = L10n.Get("FetchArtAgainYourPicksAreKept"), Glyph = "\uE91B", Invoke = () => { CloseAllPanels(); RefreshArt(g); } });
                if (g.InstallDir != null && Directory.Exists(g.InstallDir))
                    rows.Add(new PadRow { Label = L10n.Get("ShowInstallFolder"), Detail = g.InstallDir, Glyph = "", Invoke = () => { CloseAllPanels(); Process.Start(new ProcessStartInfo("explorer.exe", $"\"{g.InstallDir}\"") { UseShellExecute = true }); } });
                if (g.Source == GameSource.Manual)
                    rows.Add(new PadRow { Label = L10n.Get("RemoveFromLibrary"), Glyph = "", Invoke = () => Confirm(PanelSide.Right, L10n.Format("Remove0", g.Name), L10n.Get("Remove"), () => { LibraryService.RemoveManual(g); ShowToast(L10n.Format("Removed0", g.Name)); }) });
                if (Uninstaller.CanUninstall(g))
                    rows.Add(new PadRow
                    {
                        Label = L10n.Get("Uninstall"),
                        Detail = L10n.Get("DeletesTheGameFromThisDevice"),
                        Glyph = "\uE74D",
                        Invoke = () => Confirm(PanelSide.Right, L10n.Format("Uninstall0", g.Name), L10n.Get("Uninstall"), async () =>
                        {
                            CloseLaunch();
                            ShowToast(L10n.Format("Uninstalling0", g.Name), spinner: true, ms: 120000);
                            try
                            {
                                await Uninstaller.UninstallAsync(g);
                                ShowToast(L10n.Format("Text0WasUninstalled", g.Name));
                            }
                            catch (Exception ex)
                            {
                                DebugLogger.Log($"[Uninstall] {g.Key} failed: {ex}");
                                ShowToast(L10n.Format("CouldnTUninstall01", g.Name, ex.Message), ms: 5000);
                            }
                        }),
                    });
                rows.Add(PadRow.Section(L10n.Get("Details")));
                rows.Add(new PadRow { Label = L10n.Get("Source"), Value = () => g.SourceLabel, Enabled = true });
                rows.Add(new PadRow { Label = L10n.Get("LastPlayed"), Value = () => g.LastPlayed > 0 ? Ago(g.LastPlayed) : "never" });
                if (!g.IsApp) rows.Add(new PadRow { Label = L10n.Get("TimePlayed"), Value = () => PlayStats.Describe(g) ?? "none recorded" });
            }
            else if (focused is StoreItem s)
            {
                title = s.Title;
                var job = DownloadManager.Find(s);
                if (InstalledFor(s) is Game installed)
                    rows.Add(new PadRow { Label = L10n.Get("Play"), Glyph = "\uE768", Invoke = () => { CloseAllPanels(); OpenLaunch(installed); } });
                else if (job is { Active: true })
                {
                    rows.Add(new PadRow { Label = L10n.Get("Status"), Value = () => job.Status });
                    if (job.CanPause)
                        rows.Add(new PadRow
                        {
                            Label = job.State == DownloadState.Paused ? "Resume download" : "Pause download",
                            Glyph = job.State == DownloadState.Paused ? "\uE768" : "\uE769",
                            Invoke = () => { if (job.State == DownloadState.Paused) DownloadManager.Resume(job); else DownloadManager.Pause(job); CloseAllPanels(); },
                        });
                    rows.Add(new PadRow { Label = L10n.Get("CancelDownload"), Glyph = "\uE711", Invoke = () => Confirm(PanelSide.Right, L10n.Format("CancelDownloading0", s.Title), L10n.Get("CancelDownload"), () => DownloadManager.Cancel(job)) });
                }
                else
                    rows.Add(new PadRow { Label = L10n.Get("DownloadAndInstall"), Detail = L10n.Get("InstallsHereInScarlett"), Glyph = "\uE896", Invoke = () => { CloseAllPanels(); _ = GetStoreItemAsync(s); } });
                rows.Add(PadRow.Section(L10n.Get("Details")));
                rows.Add(new PadRow { Label = L10n.Get("Store"), Value = () => s.Source == GameSource.Xbox ? "Xbox / Game Pass" : s.Source.ToString() });
            }
            else return; // nothing selected (e.g. the "Full library" tile): ≡ is game-only

            var p = new PadPanel(PanelSide.Right, L10n.Get("Options"), title);
            p.List.SetRows(rows);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Close")));
            Push(p);
        }

        /// <summary>
        /// Rename a game (every installed copy of it). Kept across library refreshes. Store games keep their art, which is
        /// found by the store's name or ID; a game you added yourself looks for art under its new name.
        /// </summary>
        /// <summary>The game's achievements as its launcher has them: unlocked (newest first), then locked.</summary>
        private void OpenAchievements(Game g)
        {
            if (PlayStats.Achievements(g) is not { Count: > 0 } all) return;
            var rows = new List<PadRow>();
            var unlocked = all.Where(a => a.Unlocked).OrderByDescending(a => a.UnlockedAt ?? DateTimeOffset.MinValue).ToList();
            var locked = all.Where(a => !a.Unlocked).ToList();
            if (unlocked.Count > 0)
            {
                rows.Add(PadRow.Section(L10n.Format("Unlocked0", unlocked.Count)));
                foreach (var a in unlocked)
                    rows.Add(new PadRow
                    {
                        Label = a.Name, Detail = a.Description.Length > 0 ? a.Description : null, Glyph = "\uE73E",
                        Value = a.UnlockedAt is DateTimeOffset at ? () => at.LocalDateTime.ToString("d MMM yyyy") : null,
                    });
            }
            if (locked.Count > 0)
            {
                rows.Add(PadRow.Section(L10n.Format("Locked0", locked.Count)));
                foreach (var a in locked)
                    rows.Add(new PadRow
                    {
                        Label = a.Hidden ? "Hidden achievement" : a.Name,
                        Detail = a.Hidden ? "Revealed when you unlock it" : a.Description.Length > 0 ? a.Description : null,
                        Glyph = "\uE72E",
                    });
            }
            var p = new PadPanel(PanelSide.Right, L10n.Get("Achievements"), L10n.Format("Text01Of2", g.Name, unlocked.Count, all.Count));
            p.List.SetRows(rows, 1);
            p.SetHints(("B", L10n.Get("Back")));
            Push(p);
        }

        private void OpenRename(Game g)
        {
            var copies = EntryFor(g).Games.ToList();
            if (!copies.Contains(g)) copies.Add(g);
            var storeName = g.StoreName ?? g.Name;
            var box = new TextBox
            {
                Text = g.Name,
                PlaceholderText = storeName,
                FontSize = 18,
                MaxLength = 120,
                Margin = new Thickness(0, 0, 0, 16),
                IsSpellCheckEnabled = false,
            };
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Windows.System.VirtualKey.Enter) return;
                e.Handled = true;
                SaveRename(copies, box.Text);
            };
            var p = new PadPanel(PanelSide.Right, L10n.Get("Rename"), g.Name, 440) { Extra = box };
            var rows = new List<PadRow>
            {
                new PadRow { Label = L10n.Get("TypeAName"), Detail = L10n.Get("TapTheBoxToBringUpTheTouchKeyboard"), Glyph = "\uE765", Invoke = () => { box.Focus(FocusState.Programmatic); box.SelectAll(); } },
                new PadRow { Label = L10n.Get("Save"), Glyph = "\uE74E", Invoke = () => SaveRename(copies, box.Text) },
            };
            if (copies.Any(GameNames.IsRenamed))
                rows.Add(new PadRow { Label = L10n.Get("ResetToDefault"), Detail = storeName, Glyph = "\uE777", Invoke = () => SaveRename(copies, null) });
            rows.Add(new PadRow { Label = L10n.Get("Cancel"), Glyph = "\uE711", Invoke = () => p.Back?.Invoke() });
            p.List.SetRows(rows);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            Push(p);
        }

        /// <summary>Hide a game (every installed copy of it) or an app, or show it again.</summary>
        private void SetHidden(Game g, bool hidden)
        {
            var copies = g.IsApp ? new List<Game> { g } : EntryFor(g).Games.ToList();
            if (!copies.Contains(g)) copies.Add(g);
            if (hidden) CloseLaunch();
            CloseAllPanels();
            LibraryService.SetHidden(copies, hidden);
            _heroKey = null;
            _heroPath = null;
            Rebuild();
            ShowToast(hidden ? $"Hid {g.Name}. Find it under Library → Hidden." : $"{g.Name} is back in your library");
        }

        private void SaveRename(List<Game> copies, string? name)
        {
            name = name?.Trim();
            var before = copies[0].Name;
            LibraryService.Rename(copies, string.IsNullOrEmpty(name) ? null : name);
            foreach (var c in copies.Where(c => c.Source == GameSource.Manual)) ArtworkService.Forget(c); // its art follows its name
            CloseAllPanels();
            _heroKey = null;
            _heroPath = null;
            Rebuild();
            if (_pageOpen && _pageEntry != null && _pageEntry.Games.Intersect(copies).Any())
            {
                _pageEntry = EntryFor(copies[0]);
                GpTitle.Text = _pageEntry.Name;
            }
            var after = copies[0].Name;
            ShowToast(after == before ? "Name unchanged" : GameNames.IsRenamed(copies[0]) ? $"Renamed to {after}" : $"Back to {after}");
        }

        private void OpenArtMenu(Game g)
        {
            var p = new PadPanel(PanelSide.Right, L10n.Get("ChangeArtwork"), g.Name);
            p.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("Cover"), Detail = L10n.Get("LibraryGridAndHomePortraitTiles"), Glyph = "\uE8B9", Invoke = () => OpenArtPicker(g, ArtKind.Cover) },
                new PadRow { Label = L10n.Get("RectangleTile"), Detail = L10n.Get("WideAndExpandedTilesOnHome"), Glyph = "\uE8B9", Invoke = () => OpenArtPicker(g, ArtKind.Landscape) },
                new PadRow { Label = L10n.Get("Banner"), Detail = L10n.Get("HomeBackground"), Glyph = "\uE8B9", Invoke = () => OpenArtPicker(g, ArtKind.Hero) },
                new PadRow { Label = L10n.Get("Logo"), Detail = L10n.Get("TitleOnHome"), Glyph = "\uE8B9", Invoke = () => OpenArtPicker(g, ArtKind.Logo) },
                new PadRow { Label = L10n.Get("SquareTile"), Detail = L10n.Get("HomeRowInSquareAndFixedSquare"), Glyph = "\uE8B9", Invoke = () => OpenArtPicker(g, ArtKind.Square) },
                new PadRow { Label = L10n.Get("ResetAllToDefault"), Glyph = "\uE777", Invoke = () => { ArtworkService.Reset(g); CloseAllPanels(); RefreshArt(g); } },
            });
            Push(p);
        }

        private void OpenArtPicker(Game g, ArtKind kind)
        {
            var name = kind switch { ArtKind.Cover => "cover", ArtKind.Landscape => "rectangle tile", ArtKind.Hero => "banner", ArtKind.Square => "square tile", _ => "logo" };
            var grid = new CoverGrid();
            switch (kind)
            {
                case ArtKind.Cover: grid.SetAspectColumns(6, ArtworkService.CoverAspect); break;
                case ArtKind.Landscape: grid.SetAspectColumns(3, ArtworkService.LandscapeAspect); break;
                case ArtKind.Hero: grid.SetColumns(2, 500, 180); break;
                case ArtKind.Square: grid.SetAspectColumns(4, ArtworkService.TileAspect(kind)); break;
                default: grid.SetColumns(4, 240, 140); break;
            }
            var searchButton = new Button { Content = L10n.Get("SearchByGameName"), Margin = new Thickness(6, 0, 0, 8) };
            var p = new PadPanel(PanelSide.Full, L10n.Get("ChooseA") + name, g.Name) { Extra = searchButton };
            p.SetBody(grid);
            p.SetHints(("A", L10n.Get("UseThis")), ("Y", L10n.Get("Search")), ("B", L10n.Get("Back")));

            string? currentSearch = null;
            int searchRequest = 0;
            bool applying = false;
            void EditSearch()
            {
                if (!applying) OpenArtworkSearch(currentSearch ?? g.MatchName, query => _ = LoadChoicesAsync(query));
            }
            searchButton.Click += (_, _) => EditSearch();
            p.ExtraInput = b =>
            {
                if (b == PadButton.Y) { EditSearch(); return true; }
                return b != PadButton.B && grid.Handle(b);
            };
            grid.Activated += async item =>
            {
                if (applying || item.Tag is not ArtChoice choice) return;
                applying = true;
                ShowToast("Applying " + name + "…", spinner: true);
                var file = await ArtworkService.SetChoiceAsync(g, kind, choice.Url);
                applying = false;
                if (file == null) { ShowToast(L10n.Get("CouldnTDownloadThatImage")); return; }
                if (_panels.LastOrDefault() == p) CloseAllPanels();
                RefreshArtworkViews();
                ShowToast(L10n.Get("ArtworkUpdated"));
            };
            Push(p);
            _ = LoadChoicesAsync(null);

            async Task LoadChoicesAsync(string? query)
            {
                int request = ++searchRequest;
                currentSearch = query;
                p.Title = query ?? g.Name;
                grid.SetItems(Array.Empty<CoverItem>(), "Looking for artwork…");
                try
                {
                    var choices = await ArtworkService.GetChoicesAsync(g, kind, query);
                    if (request != searchRequest || !_panels.Contains(p)) return;
                    var items = new List<CoverItem>();
                    foreach (var choice in choices)
                    {
                        var item = new CoverItem
                        {
                            Tag = choice,
                            Badge = choice.Label,
                            Artwork = () => ArtworkService.GetUrlAsync(choice.ThumbUrl, "thumb_" + choice.ThumbUrl.GetHashCode().ToString("X8")),
                            DecodeWidth = kind == ArtKind.Cover ? 300 : 600,
                            ArtStretch = kind == ArtKind.Landscape || choice.CropToFill ? Stretch.UniformToFill : Stretch.Uniform,
                        };
                        items.Add(item);
                    }
                    string empty = "No artwork found. Try searching by another game name.";
                    if (ArtworkService.ApiKey == null) empty += " Add a SteamGridDB API key in Settings for more results.";
                    grid.SetItems(items, empty);
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Art] picker search failed: {ex.Message}");
                    if (request == searchRequest && _panels.Contains(p))
                        grid.SetItems(Array.Empty<CoverItem>(), "Couldn't load artwork. Search again to retry.");
                }
            }

        }

        private void OpenArtworkSearch(string current, Action<string?> search)
        {
            var box = new TextBox { Text = current, PlaceholderText = L10n.Get("GameName"), MaxLength = 180, IsSpellCheckEnabled = false };
            var p = new PadPanel(PanelSide.Right, L10n.Get("ArtworkSearch"), L10n.Get("SearchByGameName"), 440) { Extra = box };
            void Submit(string? query)
            {
                Pop();
                search(SettingsStore.Clean(query));
            }
            void TypeTitle()
            {
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
                OnScreenKeyboard.Show();
            }
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Windows.System.VirtualKey.Enter) return;
                e.Handled = true;
                Submit(box.Text);
            };
            p.Closed += OnScreenKeyboard.Hide;
            p.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("Search"), Glyph = "\uE721", Invoke = () => Submit(box.Text) },
                new PadRow { Label = L10n.Get("TypeATitle"), Glyph = "\uE765", Invoke = TypeTitle },
                new PadRow { Label = L10n.Get("UseOriginalGame"), Glyph = "\uE777", Invoke = () => Submit(null) },
            });
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            Push(p);
            DispatcherQueue.TryEnqueue(TypeTitle);
        }

        private bool _switchingControl;
        /// <summary>The progress window of the switch running now (null when none). It takes every button (OnPad).</summary>
        private ControlSwitchWindow? _switchWindow;

        /// <summary>Living-room PCs leave power to Windows: give an Ally's power control back to Armoury Crate.</summary>
        internal void HandPowerBackForLivingRoom()
        {
            if (DeviceProfile.IsLivingRoom && PowerService.ScarlettControl) TogglePowerControl();
        }

        /// <summary>Between Scarlett and the software that has the device, or had it last.</summary>
        private void TogglePowerControl() => SwitchControl(PowerService.ScarlettControl ? PowerService.HandBackTarget : null);

        // async void: anything that escaped would end the app, and a switch that fails half way must not.
        /// <summary>
        /// Hand the device to Scarlett (null) or to one of the control apps (a <see cref="ControlSoftware"/> id), in one
        /// admin prompt however many apps it turns off or on, with a window showing each step.
        /// </summary>
        private async void SwitchControl(string? target)
        {
            if (_switchingControl) return;
            _switchingControl = true;
            try
            {
                bool toScarlett = target == null;
                if (toScarlett && !PowerService.Supported)
                {
                    ShowToast(DeviceProfile.IsLivingRoom ? L10n.Get("LivingRoomPowerManagedByWindows")
                        : PowerService.UnavailableReason ?? L10n.Get("PowerUnavailableNotAnAlly"));
                    return;
                }
                // An app Scarlett can't switch off itself (Handheld Companion) has to be closed first.
                if (await PowerService.SwitchBlockedByAsync(target) is { } blocking)
                {
                    ShowToast(L10n.Format("CloseAppToSwitchDeviceControl", blocking), ms: 5000);
                    return;
                }
                string name = target == null ? "Scarlett" : ControlAppName(target);
                // The app already in control, chosen again: that turns off the apps running beside it.
                bool again = target != null && !PowerService.ScarlettControl && PowerService.ControlOwner.Id == target;
                var plan = await PowerService.PlanSwitchAsync(target, again: again);
                await RunSwitchAsync(name,
                    target == null ? L10n.Get("ScarlettNowControlsPerformance") : L10n.Format("App0ControlsPerformance", name),
                    plan, progress => PowerService.SwitchControlAsync(target, progress, again));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] switching control failed: {ex.GetType().Name} {ex.Message}");
                ShowToast(L10n.Get("NotChangedAdminPromptDeclined"));
            }
            finally { _switchingControl = false; }
            RefreshPowerViews();
        }

        /// <summary>
        /// Run one switch: with nothing planned (it would change nothing) just the service call; otherwise behind the
        /// progress window, which follows the steps as the service reports them. Returns once the window has closed.
        /// </summary>
        /// <param name="name">Where the device goes, for the title ("Switching to G-Helper").</param>
        /// <param name="success">The result line on success.</param>
        private async Task RunSwitchAsync(string name, string success, IReadOnlyList<ControlSwitchStep> plan,
            Func<IProgress<ControlSwitchStep>?, Task<bool>> run)
        {
            if (plan.Count == 0)
            {
                bool done = await run(null);
                DebugLogger.Log($"[Power] switch to {name} with nothing to do: {(done ? "ok" : "failed")}");
                return;
            }
            var steps = plan.ToList();
            var window = new ControlSwitchWindow(L10n.Format("SwitchingTo0", name), steps.Select(SwitchStepLine).ToList(),
                L10n.Get("SwitchStepSlowHelp"), slowFrom: steps.IndexOf(ControlSwitchStep.Approve) + 1);
            var closed = new TaskCompletionSource();
            window.Closed += () =>
            {
                if (_switchWindow == window) _switchWindow = null;
                if (_panels.Count == 0 && _menuOpen) GameMenuOverlay.Focus(FocusState.Programmatic);
                else Focus(FocusState.Programmatic);
                closed.TrySetResult();
            };
            ShowSwitchWindow(window);

            // Created here, on the UI thread, so the reports arrive here; each one is a step starting.
            var progress = new Progress<ControlSwitchStep>(step =>
            {
                int index = steps.IndexOf(step);
                if (DispatcherQueue.HasThreadAccess) window.SetCurrent(index);
                else DispatcherQueue.TryEnqueue(() => window.SetCurrent(index));
            });
            bool ok;
            try { ok = await run(progress); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] switch to {name} failed: {ex.GetType().Name} {ex.Message}");
                ok = false;
            }
            if (ok) window.Succeed(success);
            else window.Fail(L10n.Get("NotChangedAdminPromptDeclined"));
            await closed.Task;
        }

        /// <summary>Over everything but the toast, wherever Scarlett is (Settings in either layout, another panel, Home).</summary>
        private void ShowSwitchWindow(ControlSwitchWindow window)
        {
            _switchWindow = window;
            int toast = Root.Children.IndexOf(Toast);
            if (toast >= 0) Root.Children.Insert(toast, window);
            else Root.Children.Add(window);
            // Keys reach OnKeyDown (and so the window), not a text box behind it.
            Focus(FocusState.Programmatic);
            UiSound.Play(ElementSoundKind.Show);
        }

        /// <summary>A step's line in the progress window, and the help shown under the list while it runs.</summary>
        private static (string Label, string? Help) SwitchStepLine(ControlSwitchStep step) => step switch
        {
            // Windows' prompt names Windows PowerShell (it runs the handoff), not Scarlett: say so, so it isn't declined.
            ControlSwitchStep.Approve => (L10n.Get("SwitchStepApprove"), L10n.Get("SwitchStepApproveHelp")),
            ControlSwitchStep.MakerOff => (L10n.Format("SwitchStepTurnOff0", MakerName()), null),
            ControlSwitchStep.GHelperOff => (L10n.Format("SwitchStepClose0", ControlAppName(ControlSoftware.GHelper)), null),
            ControlSwitchStep.MakerOn => (L10n.Format("SwitchStepTurnOn0", MakerName()), null),
            ControlSwitchStep.GHelperOn => (L10n.Format("SwitchStepStart0", ControlAppName(ControlSoftware.GHelper)), null),
            ControlSwitchStep.Widget => (L10n.Get("SwitchStepWidget"), null),
            ControlSwitchStep.Controls => (L10n.Get("SwitchStepControls"), null),
            _ => (L10n.Get("SwitchStepFinish"), null),
        };

        /// <summary>The display name of a control app, from what was detected; its usual name when it wasn't.</summary>
        private static string ControlAppName(string id)
        {
            foreach (var app in PowerService.ControlChoices)
                if (app.Id == id) return app.Name;
            if (PowerService.ControlOwner.Id == id) return PowerService.ControlOwner.Name;
            return id switch
            {
                ControlSoftware.ArmouryCrate => "Armoury Crate",
                ControlSoftware.LegionSpace => "Legion Space",
                ControlSoftware.GHelper => "G-Helper",
                ControlSoftware.HandheldCompanion => "Handheld Companion",
                _ => PowerService.OemSoftware,
            };
        }

        /// <summary>The device maker's software (Armoury Crate, Legion Space), whichever app has the device now.</summary>
        private static string MakerName()
        {
            foreach (var app in PowerService.ControlChoices)
                if (app.Maker) return app.Name;
            if (PowerService.ControlOwner is { Maker: true } owner) return owner.Name;
            return LegionModel.Current != null ? "Legion Space" : "Armoury Crate";
        }

        /// <summary>Rows in Settings follow power control (power defaults, hold shortcuts, the living-room row): build them again.</summary>
        private void RefreshPowerViews()
        {
            if (ActiveSettings is { } settings) settings.Rebuild();
            else if (_panels.Count > 0) _panels[^1].List.RefreshValues();
        }

        /// <summary>The control apps the Performance control rows were built with (choices and keep rows, by id), to tell when they changed.</summary>
        private string? _controlChoicesShown;

        private static string ControlChoicesKey() => string.Join("|", PowerService.ControlChoices.Select(app => app.Id))
            + "#" + string.Join("|", PowerService.KeepChoices.Select(app => app.Id));

        /// <summary>
        /// While Settings is open: a control app started or stopped. Its rows follow without moving the focus: the values
        /// and notes are read again, or the rows are built again when the Performance control list itself changed. Left
        /// alone while a switch runs (its window is up, and Settings is built again when it ends).
        /// </summary>
        private void OnControlStatusChanged()
        {
            if (_switchWindow != null || _switchingControl || ActiveSettings is not { } settings) return;
            if (_controlChoicesShown != null && _controlChoicesShown != ControlChoicesKey()) settings.Rebuild();
            else settings.Refresh();
        }

        /// <summary>
        /// "Also running: G-Helper. Both act on power limits and the controller (mode and button mapping)." for the
        /// control apps that run beside the one in control; null when none does.
        /// </summary>
        private static string? AlsoRunningNote(ControlStatus status)
        {
            if (status.AlsoRunning.Count == 0) return null;
            var names = status.AlsoRunning.Select(app => IsKeptIn(status, app.Id) ? L10n.Format("AppKept0", app.Name) : app.Name);
            var sentences = new List<string> { L10n.Format("ControlAlsoRunning0", JoinNames(names)) };
            if (ConflictText(status) is { } conflicts) sentences.Add(conflicts);
            // G-Helper beside Scarlett with its controller mode on Auto turns the controls into a mouse outside games:
            // say which of its settings ends that.
            string gHelper = ControlAppName(ControlSoftware.GHelper);
            if (status.Scarlett && status.Conflicts.Any(conflict =>
                    conflict.Resource.HasFlag(ControlResource.Controller) && conflict.Apps.Contains(gHelper)))
                sentences.Add(L10n.Get("GHelperControllerAdvice"));
            return JoinSentences(sentences);
        }

        private static bool IsKeptIn(ControlStatus status, string id) => status.Kept.Any(kept => kept.Id == id);

        /// <summary>The apps running beside the one in control that the user didn't choose to keep: the ones to name, turn off or ask about.</summary>
        private static List<ControlAppState> NotKept(ControlStatus status) =>
            status.AlsoRunning.Where(app => !IsKeptIn(status, app.Id)).ToList();

        /// <summary>
        /// What the running parties both act on, from <see cref="ControlStatus.Conflicts"/>: one sentence per set of
        /// parties ("Both act on power limits and the hardware buttons."); null when nothing overlaps.
        /// </summary>
        private static string? ConflictText(ControlStatus status)
        {
            // The one in control and everything else running: with only two, "Both" says who.
            int parties = status.AlsoRunning.Count + 1;
            var sentences = new List<string>();
            foreach (var group in status.Conflicts.GroupBy(conflict => string.Join("\n", conflict.Apps)))
            {
                var apps = group.First().Apps;
                if (apps.Count < 2) continue;
                string what = JoinNames(group.SelectMany(conflict => ResourceNames(conflict.Resource)).Distinct());
                sentences.Add(apps.Count == 2 && parties == 2 ? L10n.Format("ControlBothActOn0", what)
                    : apps.Count == 2 ? L10n.Format("ControlTwoActOn012", apps[0], apps[1], what)
                    : L10n.Format("ControlAllActOn01", JoinNames(apps), what));
            }
            return sentences.Count == 0 ? null : JoinSentences(sentences);
        }

        private static IEnumerable<string> ResourceNames(ControlResource resource)
        {
            if (resource.HasFlag(ControlResource.Power)) yield return L10n.Get("ControlResourcePower");
            if (resource.HasFlag(ControlResource.Controller)) yield return L10n.Get("ControlResourceController");
            if (resource.HasFlag(ControlResource.Buttons)) yield return L10n.Get("ControlResourceButtons");
        }

        /// <summary>"A", "A and B", "A, B and C", in the language's own words.</summary>
        private static string JoinNames(IEnumerable<string> names)
        {
            var list = names.ToList();
            if (list.Count <= 1) return list.Count == 0 ? "" : list[0];
            string head = list[0];
            for (int i = 1; i < list.Count - 1; i++) head = L10n.Format("ListMore01", head, list[i]);
            return L10n.Format("ListAnd01", head, list[^1]);
        }

        /// <summary>Sentences one after another: a space after one that ends in Latin punctuation, none after "。".</summary>
        private static string JoinSentences(IReadOnlyList<string> sentences)
        {
            var text = new System.Text.StringBuilder();
            foreach (var sentence in sentences)
            {
                if (text.Length > 0 && text[text.Length - 1] < 0x2E80) text.Append(' ');
                text.Append(sentence);
            }
            return text.ToString();
        }

        private bool _armouryCrateAsked;

        /// <summary>
        /// When Scarlett comes to the front: if it controls performance but other control apps run again (another app
        /// switched Armoury Crate back on, G-Helper was started for its fans or lighting), name each of them and what they
        /// act on alongside Scarlett, and offer to switch them off again (one prompt), to hand the device to one of them,
        /// or to leave it. An app Scarlett can't switch (Handheld Companion) is named as one to close by hand. Asked once
        /// per session. With another app in control there is no prompt: the Performance control row says what runs.
        /// </summary>
        private async Task CheckArmouryCrateAsync()
        {
            if (_armouryCrateAsked || _switchingControl || !PowerService.Supported || !PowerService.ScarlettControl
                || !SettingsStore.Data.OnboardingCompleted) return;
            string? reason = await Task.Run(() => PowerService.TakenBackReason());
            if (reason == null || _armouryCrateAsked || _switchingControl || !PowerService.ScarlettControl
                || TourActive || _panels.Count > 0 || _menuOpen || _pageOpen) return;
            _armouryCrateAsked = true;
            var status = PowerService.ControlStatus;
            // Kept apps run beside Scarlett on purpose: never named, turned off or asked about here.
            var running = NotKept(status);
            DebugLogger.Log($"[Power] {PowerService.OemSoftware} is back on: {reason}; running: {string.Join(", ", running.Select(app => app.Name))}");

            var rows = new List<PadRow>();
            string title;
            if (running.Count == 0)
            {
                // The maker's software was switched back on but isn't running yet: today's wording.
                title = PowerService.Oem(L10n.Get("ArmouryCrateIsBackOn"));
                rows.Add(new PadRow { Label = PowerService.Oem(L10n.Get("AnotherAppTurnedArmouryCrateBackOn")), Enabled = false,
                    Detail = PowerService.Oem(L10n.Get("AnotherAppTurnedArmouryCrateBackOnDescription")) });
                rows.Add(new PadRow { Label = PowerService.Oem(L10n.Get("TurnArmouryCrateOffAgain")), Glyph = "",
                    Detail = PowerService.Oem(L10n.Get("TurnArmouryCrateOffAgainDescription")),
                    Invoke = () => { Pop(); RetakeArmouryCrate(); } });
                rows.Add(new PadRow { Label = PowerService.Oem(L10n.Get("LetArmouryCrateControlPerformance")), Glyph = "",
                    Detail = PowerService.Oem(L10n.Get("LetArmouryCrateControlPerformanceDescription")),
                    Invoke = () => { Pop(); TogglePowerControl(); } });
            }
            else
            {
                string names = JoinNames(running.Select(app => app.Name));
                title = running.Count == 1 ? PowerService.Oem(L10n.Get("ArmouryCrateIsBackOn"), running[0].Name)
                    : L10n.Format("ControlAppsBackOn0", names);
                rows.Add(new PadRow { Label = L10n.Format("ControlRunningBesideScarlett0", names), Enabled = false,
                    Detail = ConflictText(status) ?? L10n.Get("DeviceControlOnlyOne") });
                var scripted = running.Where(app => app.Scripted).ToList();
                if (scripted.Count > 0)
                    rows.Add(new PadRow { Label = L10n.Format("TurnAppsOffAgain0", JoinNames(scripted.Select(app => app.Name))), Glyph = "",
                        Detail = L10n.Get("TurnArmouryCrateOffAgainDescription"),
                        Invoke = () => { Pop(); RetakeArmouryCrate(); } });
                foreach (var app in running.Where(app => !app.Scripted))
                    rows.Add(new PadRow { Label = L10n.Format("CloseAppByHand0", app.Name), Enabled = false,
                        Detail = L10n.Format("CloseAppByHandDescription0", app.Name) });
                foreach (var app in scripted)
                {
                    string id = app.Id;
                    rows.Add(new PadRow { Label = PowerService.Oem(L10n.Get("LetArmouryCrateControlPerformance"), app.Name), Glyph = "",
                        Detail = PowerService.Oem(L10n.Get("LetArmouryCrateControlPerformanceDescription"), app.Name),
                        Invoke = () => { Pop(); SwitchControl(id); } });
                }
                foreach (var app in running.Where(PowerService.CanKeep))
                {
                    string id = app.Id, name = app.Name;
                    rows.Add(new PadRow { Label = L10n.Format("KeepAppRunning0", name), Glyph = "\uE718",
                        Detail = L10n.Format("KeepAppRunningPromptDescription0", name),
                        Invoke = () =>
                        {
                            PowerService.SetKept(id, true);
                            Pop();
                            ShowToast(L10n.Format("AppStaysOnBesideScarlett0", name));
                        } });
                }
                if (scripted.Count == 0)
                    rows.Add(new PadRow { Label = PowerService.Oem(L10n.Get("LetArmouryCrateControlPerformance")), Glyph = "",
                        Detail = PowerService.Oem(L10n.Get("LetArmouryCrateControlPerformanceDescription")),
                        Invoke = () => { Pop(); TogglePowerControl(); } });
            }
            rows.Add(new PadRow { Label = L10n.Get("NotNow"), Glyph = "", Detail = L10n.Get("AskAgainTheNextTimeScarlettStarts"), Invoke = Pop });

            var p = new PadPanel(PanelSide.Right, L10n.Get("Performance"), title, 480);
            p.List.SetRows(rows, 1);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("NotNow")));
            Push(p);
        }

        // async void: see SwitchControl.
        /// <summary>Scarlett is in control but other apps came back: switch them off again, with the progress window.</summary>
        private async void RetakeArmouryCrate()
        {
            if (_switchingControl) return;
            _switchingControl = true;
            try
            {
                if (await PowerService.SwitchBlockedByAsync(null) is { } blocking)
                {
                    ShowToast(L10n.Format("CloseAppToSwitchDeviceControl", blocking), ms: 5000);
                    return;
                }
                // Named before the switch: afterwards nothing else runs.
                var back = NotKept(PowerService.ControlStatus).Where(app => app.Scripted).Select(app => app.Name).ToList();
                string success = back.Count switch
                {
                    0 => PowerService.Oem(L10n.Get("ArmouryCrateIsOffAgainScarlettControlsPerformance"), MakerName()),
                    1 => PowerService.Oem(L10n.Get("ArmouryCrateIsOffAgainScarlettControlsPerformance"), back[0]),
                    _ => L10n.Format("AppsAreOffAgain0", JoinNames(back)),
                };
                var plan = await PowerService.PlanSwitchAsync(null, retake: true);
                await RunSwitchAsync("Scarlett", success, plan, PowerService.RetakeControlAsync);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] switching {PowerService.OemSoftware} off again failed: {ex.GetType().Name} {ex.Message}");
                ShowToast(L10n.Get("NotChangedAdminPromptDeclined"));
            }
            finally { _switchingControl = false; }
            RefreshPowerViews();
        }

        /// <summary>
        /// When Scarlett comes to the front on an Ally that G-Helper controls: G-Helper's Auto controller mode puts the
        /// built-in controls in mouse mode whenever no game is rendering, which includes Scarlett's own screens, so the
        /// gamepad stops reaching Scarlett. Say so and offer the two ways out: Gamepad mode in G-Helper, or Scarlett
        /// control (which switches G-Helper off). Shares the one ask per session with the other check; "Keep G-Helper"
        /// ends it for good. Rows can be tapped: the controls may well be a mouse right now.
        /// </summary>
        private async Task CheckGHelperControllerModeAsync()
        {
            if (_armouryCrateAsked || _switchingControl || PowerService.ScarlettControl || DeviceProfile.IsLivingRoom
                || AllyModel.Current == null || SettingsStore.Data.GHelperMouseModeNoticeDismissed
                || !SettingsStore.Data.OnboardingCompleted) return;
            bool auto = await Task.Run(() =>
            {
                ControlApps.Refresh();
                return PowerService.ControlOwner is { Id: ControlSoftware.GHelper, Running: true } && ControlApps.GHelperControllerModeAuto();
            });
            if (!auto || PowerService.ScarlettControl || _armouryCrateAsked || _switchingControl
                || TourActive || _panels.Count > 0 || _menuOpen || _pageOpen) return;
            _armouryCrateAsked = true;
            DebugLogger.Log("[Power] G-Helper is in control with its controller mode on Auto: the controls become a mouse outside games");

            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("GHelperMouseMode"), Enabled = false, Detail = L10n.Get("GHelperMouseModeDescription") },
            };
            if (PowerService.Supported)
                rows.Add(new PadRow { Label = L10n.Get("LetScarlettControlPerformance"), Glyph = "\uE945",
                    Detail = L10n.Get("GHelperLetScarlettControlDescription"),
                    Invoke = () => { Pop(); SwitchControl(null); } });
            rows.Add(new PadRow { Label = L10n.Get("GHelperKeep"), Glyph = "\uE7E8", Detail = L10n.Get("GHelperKeepDescription"),
                Invoke = () => { SettingsStore.Data.GHelperMouseModeNoticeDismissed = true; SettingsStore.Save(); Pop(); } });
            rows.Add(new PadRow { Label = L10n.Get("NotNow"), Glyph = "\uE711", Detail = L10n.Get("AskAgainTheNextTimeScarlettStarts"), Invoke = Pop });
            var p = new PadPanel(PanelSide.Right, L10n.Get("Controller"), "G-Helper", 480);
            p.List.SetRows(rows, 1);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("NotNow")));
            Push(p);
        }

        /// <summary>
        /// When Scarlett comes to the front: the mirror of <see cref="CheckArmouryCrateAsync"/>. The setting says Armoury
        /// Crate controls performance, but Armoury Crate is switched off: a switch to Scarlett that didn't finish (Scarlett
        /// closed while the admin prompt was up). Nothing manages power then, and the Command Center button does nothing.
        /// Offer to finish the switch or turn Armoury Crate back on. Asked once per session, like the other check.
        /// </summary>
        private async Task CheckUnfinishedSwitchAsync()
        {
            if (_armouryCrateAsked || _switchingControl || !PowerService.Supported || PowerService.ScarlettControl
                || !SettingsStore.Data.OnboardingCompleted) return;
            bool unfinished = await Task.Run(() => PowerService.SwitchUnfinished());
            if (!unfinished || PowerService.ScarlettControl || _armouryCrateAsked || _switchingControl
                || TourActive || _panels.Count > 0 || _menuOpen || _pageOpen) return;
            _armouryCrateAsked = true;
            DebugLogger.Log($"[Power] {PowerService.OemSoftware} is off but the setting says it controls performance: a switch didn't finish");

            var p = new PadPanel(PanelSide.Right, L10n.Get("Performance"), L10n.Get("NothingIsControllingPerformance"), 480);
            p.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("ASwitchDidNotFinish"), Enabled = false,
                    Detail = PowerService.Oem(L10n.Get("ASwitchDidNotFinishDescription")) },
                new PadRow { Label = L10n.Get("LetScarlettControlPerformance"), Glyph = "\uE945",
                    Detail = PowerService.Oem(L10n.Get("LetScarlettControlPerformanceDescription")),
                    Invoke = () => { Pop(); FinishScarlettControl(); } },
                new PadRow { Label = PowerService.Oem(L10n.Get("TurnArmouryCrateBackOn")), Glyph = "\uE7E8",
                    Detail = PowerService.Oem(L10n.Get("TurnArmouryCrateBackOnDescription")),
                    Invoke = () => { Pop(); TurnArmouryCrateBackOn(); } },
                new PadRow { Label = L10n.Get("NotNow"), Glyph = "\uE711", Detail = L10n.Get("AskAgainTheNextTimeScarlettStarts"), Invoke = Pop },
            }, 1);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("NotNow")));
            Push(p);
        }

        /// <summary>Armoury Crate is already off: only the setting changes, so there is no admin prompt.</summary>
        private async void FinishScarlettControl()
        {
            if (_switchingControl) return;
            _switchingControl = true;
            try
            {
                bool ok = await PowerService.FinishScarlettControlAsync();
                ShowToast(ok ? L10n.Get("ScarlettNowControlsPerformance") : L10n.Get("NotChangedAdminPromptDeclined"));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] finishing the switch failed: {ex.GetType().Name} {ex.Message}");
                ShowToast(L10n.Get("NotChangedAdminPromptDeclined"));
            }
            finally { _switchingControl = false; }
            RefreshPowerViews();
        }

        private async void TurnArmouryCrateBackOn()
        {
            if (_switchingControl) return;
            _switchingControl = true;
            try
            {
                ShowToast(PowerService.Oem(L10n.Get("ApproveAdminPromptTurnArmouryBackOn")), spinner: true, ms: 60000);
                bool ok = await PowerService.TurnOemSoftwareBackOnAsync();
                ShowToast(ok ? PowerService.Oem(L10n.Get("ArmouryCrateControlsPerformanceAgain")) : L10n.Get("NotChangedAdminPromptDeclined"));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] turning {PowerService.OemSoftware} back on failed: {ex.GetType().Name} {ex.Message}");
                ShowToast(L10n.Get("NotChangedAdminPromptDeclined"));
            }
            finally { _switchingControl = false; }
            RefreshPowerViews();
        }

        /// <param name="stepper">Drawn as a stepper (Settings); the System panel keeps its plain ‹ value › row.</param>
        private PadRow DefaultPowerRow(PowerSource source, bool stepper = false) => new()
        {
            Stepper = stepper,
            Label = (source == PowerSource.Battery ? L10n.Get("DefaultOnBattery") : L10n.Get("DefaultPluggedIn"))
                + (PowerService.ScarlettControl ? "" : L10n.Get("ModeSuffix")),
            Detail = PowerService.Supported ? L10n.Get("OutsideGamesAndForGamesWithoutLimit") : PowerService.UnavailableReason,
            Glyph = source == PowerSource.Battery ? "\uE859" : "\uE83E",
            Enabled = PowerService.Supported,
            Value = () => PowerService.Describe(PowerService.DefaultWatts(source)) + (PowerService.Source == source ? L10n.Get("NowSuffix") : ""),
            Adjust = dir => { PowerService.SetDefaultWatts(source, PowerService.Step(PowerService.DefaultWatts(source), dir)); UpdateHeroMeta(); },
        };

        /// <summary>A game's power limits: one for battery, one for plugged in. Left/right changes, A resets to default.</summary>
        private void OpenGamePower(Game g)
        {
            PadRow Row(PowerSource source) => new()
            {
                Label = source == PowerSource.Battery ? "On battery" : "Plugged in",
                Detail = PowerService.Source == source ? "Applies right now" : null,
                Glyph = source == PowerSource.Battery ? "\uE859" : "\uE83E",
                Value = () => PowerService.AdaptiveSupported && PowerService.AdaptiveProfile(g, source) is { } adaptive
                    ? $"Auto TDP · {adaptive.TargetFps} FPS"
                    : PowerService.GameWatts(g, source) is int w && w >= 0
                        ? PowerService.Describe(w)
                        : "Default (" + PowerService.Describe(PowerService.DefaultWatts(source)) + ")",
                Adjust = dir => { PowerService.SetGameWatts(g, source, PowerService.StepGame(PowerService.GameWatts(g, source), dir)); UpdateHeroMeta(); },
                Invoke = () => { PowerService.SetGameWatts(g, source, -1); UpdateHeroMeta(); },
            };
            if (!PowerService.ScarlettControl)
            {
                // Armoury Crate ignores outside changes, so per-game limits only work with Scarlett's own control.
                var ac = new PadPanel(PanelSide.Right, L10n.Get("Performance"), g.Name, 440);
                ac.List.SetRows(new[]
                {
                    new PadRow { Label = PowerService.Oem(L10n.Get("ArmouryCrateIsControllingPerformance")), Enabled = false,
                        Detail = PowerService.Oem(L10n.Get("ArmouryCrateIsControllingPerformanceDescription")) },
                    new PadRow { Label = L10n.Get("UseScarlettPerformanceControl"), Glyph = "\uE945",
                        Detail = PowerService.Oem(L10n.Get("UseScarlettPerformanceControlDescription")),
                        Invoke = () => { Pop(); TogglePowerControl(); } },
                    new PadRow { Label = L10n.Get("PowerDrawNow"), Enabled = false, Value = () => PowerService.SystemDrawWatts is double w ? $"{w:0.0} W" : "— (plugged in)" },
                }, 1);
                ac.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
                Push(ac);
                return;
            }
            var p = new PadPanel(PanelSide.Right, L10n.Get("PowerLimits"), g.Name, 440);
            var rows = new List<PadRow> { Row(PowerSource.Battery), Row(PowerSource.Plugged) };
            if (PowerService.AdaptiveSupported)
            {
                rows.Add(new PadRow { Label = "Auto TDP on battery", Invoke = () => OpenAdaptivePower(g, PowerSource.Battery) });
                rows.Add(new PadRow { Label = "Auto TDP plugged in", Invoke = () => OpenAdaptivePower(g, PowerSource.Plugged) });
            }
            rows.Add(PadRow.Section(L10n.Get("HowItWorks")));
            rows.Add(new PadRow { Label = PowerService.Oem(L10n.Get("ScarlettSetsTheseExactLimitsWhile")), Enabled = false });
            rows.Add(new PadRow { Label = L10n.Get("PowerDrawNow"), Enabled = false,
                Value = () => PowerService.SystemDrawWatts is double w ? $"{w:0.0} W" : "— (plugged in)" });
            p.List.SetRows(rows, PowerService.Source == PowerSource.Battery ? 0 : 1);
            p.SetHints(("←", "→"), ("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            Push(p);
        }

        private void OpenAdaptivePower(Game game, PowerSource source)
        {
            int max = PowerService.MaxWatts;
            var current = PowerService.AdaptiveProfile(game, source);
            var draft = current ?? new AdaptivePowerProfile(60, 12, Math.Min(max, source == PowerSource.Battery ? 20 : 25));
            int lower = Math.Clamp(draft.MinimumWatts, PowerService.MinWatts, max);
            draft = draft with { MinimumWatts = lower, MaximumWatts = Math.Clamp(draft.MaximumWatts, lower, max) };
            var panel = new PadPanel(PanelSide.Right, "Auto TDP (experimental)", PowerService.SourceName(source), 440);
            void Save(AdaptivePowerProfile? profile)
            {
                PowerService.SetAdaptiveProfile(game, source, profile);
                Pop();
            }

            void Preset(int fps, int min, int limit)
            {
                draft = new(fps, Math.Max(PowerService.MinWatts, min), Math.Min(max, limit));
                panel.List.RefreshValues();
            }

            panel.List.SetRows(new[]
            {
                new PadRow { Label = "Target FPS", Value = () => draft.TargetFps.ToString(), Adjust = direction =>
                    {
                        var targets = PowerService.AdaptiveFrameTargets;
                        int index = Array.IndexOf(targets, draft.TargetFps);
                        draft = draft with { TargetFps = targets[Math.Clamp(index + direction, 0, targets.Length - 1)] };
                    } },
                new PadRow { Label = "Minimum power", Value = () => $"{draft.MinimumWatts} W", Adjust = direction =>
                    draft = draft with { MinimumWatts = Math.Clamp(draft.MinimumWatts + direction, PowerService.MinWatts, draft.MaximumWatts) } },
                new PadRow { Label = "Maximum power", Value = () => $"{draft.MaximumWatts} W", Adjust = direction =>
                    draft = draft with { MaximumWatts = Math.Clamp(draft.MaximumWatts + direction, draft.MinimumWatts, max) } },
                PadRow.Section("Presets"),
                new PadRow { Label = "Battery Saver", Invoke = () => Preset(30, 7, 15) },
                new PadRow { Label = "Balanced", Invoke = () => Preset(45, 12, 20) },
                new PadRow { Label = "Performance", Invoke = () => Preset(60, 17, source == PowerSource.Battery ? 25 : 30) },
                new PadRow { Label = "Apply profile", Detail = "For games with frame generation off", Invoke = () => Save(draft) },
                new PadRow { Label = "Disable Auto TDP", Enabled = current != null, Invoke = () => Save(null) },
            });
            panel.SetHints(("←", "→"), ("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            Push(panel);
        }

        private void OfferArtworkRefresh()
        {
            var settings = SettingsStore.Data;
            if (!settings.OnboardingCompleted || settings.XboxArtworkUpdateSeen || Visibility != Visibility.Visible
                || _tab != Tab.Home || _panels.Count > 0 || TourActive || _pageOpen || _menuOpen || _mediaOpen
                || GameStarting || !GameSession.IsForeground(App.MainHwnd))
                return;
            var xboxGames = LibraryService.Games.Where(game => game.Source == GameSource.Xbox).ToArray();
            if (xboxGames.Length == 0) return;

            var panel = new PadPanel(PanelSide.Full, L10n.Get("ArtworkUpdate"), L10n.Get("FixXboxTileArtwork"))
            {
                Extra = new TextBlock
                {
                    Text = L10n.Get("XboxArtworkThatUsedOldTile"),
                    FontSize = 17,
                    TextWrapping = TextWrapping.WrapWholeWords,
                    Margin = new Thickness(16, 0, 16, 20),
                }
            };
            panel.Closed += () =>
            {
                settings.XboxArtworkUpdateSeen = true;
                SettingsStore.Save();
            };
            panel.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("FixXboxArtwork"), Glyph = "\uE72C", Invoke = async () =>
                    {
                        Pop();
                        ShowToast(L10n.Get("LookingForXboxArtworkThatFits"), spinner: true, ms: 60000);
                        try
                        {
                            int updated = await ArtworkService.RefreshXboxTileArtAsync(xboxGames);
                            if (updated > 0) RefreshArtworkViews();
                            ShowToast(updated switch
                            {
                                0 => L10n.Get("XboxArtworkNoReplacement"),
                                1 => L10n.Get("XboxArtworkUpdatedSingle"),
                                _ => L10n.Format("XboxArtworkUpdatedCount", updated),
                            });
                        }
                        catch (Exception ex)
                        {
                            DebugLogger.Log($"[Art] artwork refresh failed: {ex.Message}");
                            ShowToast(L10n.Get("CouldnTRefreshXboxArtwork"));
                        }
                    } },
                new PadRow { Label = L10n.Get("KeepCurrentArtwork"), Glyph = "\uE73E", Invoke = Pop },
            }, 1);
            panel.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("KeepCurrent")));
            Push(panel);
        }

        private void RefreshArt(Game game)
        {
            ArtworkService.Forget(game);
            RefreshArtworkViews();
            ShowToast("Refreshing artwork for " + game.Name);
        }

        private void RefreshArtworkViews()
        {
            _heroKey = null;
            _heroPath = null;
            if (!RowLayout)
            {
                QrStrip.Tag = null;
                RefreshQuickResumeUi();
            }
            Rebuild();
        }

        // ── View: System panel (power + settings) ───────────────────────

        private void OpenSystem()
        {
            var (pct, charging) = BatteryState();
            var status = pct is int p ? $"{p}%{(charging ? " · charging" : "")}" : "Plugged in";
            var panel = new PadPanel(PanelSide.Left, ClockString(), status, 380);
            var rows = new List<PadRow>
            {
                PadRow.Section(L10n.Get("Power")),
                new PadRow { Label = L10n.Get("Sleep"), Glyph = "", Invoke = () => { CloseAllPanels(); PowerActions.Sleep(); } },
                new PadRow { Label = L10n.Get("Restart"), Glyph = "", Invoke = () => Confirm(PanelSide.Left, L10n.Get("RestartTheDevice"), L10n.Get("Restart"), PowerActions.Restart) },
                new PadRow { Label = L10n.Get("ShutDown"), Glyph = "", Invoke = () => Confirm(PanelSide.Left, L10n.Get("ShutDownTheDevice"), L10n.Get("ShutDown"), PowerActions.ShutDown) },
                new PadRow { Label = L10n.Get("SwitchToDesktopMode"), Detail = L10n.Get("LeaveXboxModeAndCloseScarlett"), Glyph = "", Invoke = () => Confirm(PanelSide.Left, L10n.Get("SwitchToDesktopMode2"), L10n.Get("SwitchToDesktop"), () => ExitToDesktopRequested?.Invoke(this, EventArgs.Empty)) },
            };
            if (PowerService.Supported)
            {
                rows.Add(PadRow.Section(L10n.Get("Performance")));
                rows.Add(DefaultPowerRow(PowerSource.Battery));
                rows.Add(DefaultPowerRow(PowerSource.Plugged));
                rows.Add(new PadRow
                {
                    Label = L10n.Get("PowerDrawNow"),
                    Detail = L10n.Get("PowerDrawNowDescription"),
                    Glyph = "\uE83E",
                    Enabled = false,
                    Value = () => PowerService.SystemDrawWatts is double w ? $"{w:0.0} W" : "—",
                });
            }
            rows.Add(PadRow.Section("Scarlett"));
            rows.Add(new PadRow { Label = "Quick Access overlay", Glyph = "\uE713", Invoke = () => OpenQuickAccess(IntPtr.Zero) });
            if (DeviceProfile.IsLivingRoom)
            {
                rows.Add(new PadRow { Label = "Quick Settings", Glyph = "\uE713", Invoke = OpenLivingRoomQuickSettings });
                rows.Add(new PadRow { Label = "Running games", Glyph = "\uE737", Invoke = OpenRunningGames });
            }
            rows.Add(new PadRow { Label = L10n.Get("Settings"), Glyph = "", Invoke = OpenSettings });
            panel.List.SetRows(rows);
            panel.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Close")));
            Push(panel);
        }

        private bool _epicSignedIn;

        private async void OpenEpicSignIn(Action? after)
        {
            var settings = ActiveSettings;
            var origin = settings?.ActivePage;
            ShowToast(L10n.Get("CheckingYourEpicAccount"), spinner: true);
            try
            {
                if (await Legendary.IsSignedInAsync())
                {
                    _epicSignedIn = true;
                    ActiveSettings?.Refresh();
                    _ = LoadOwnedAsync(force: true);
                    ShowToast(L10n.Get("SignedInToEpicGames"));
                    after?.Invoke();
                    return;
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Epic] status check failed: {ex.GetType().Name}"); }

            Toast.Opacity = 0;
            if (settings != null && (settings != ActiveSettings || settings.ActivePage != origin)) return;

            bool launcher = Legendary.LauncherSignInFound;
            var panel = new PadPanel(PanelSide.Full, "Epic Games", L10n.Get("SignIn"), settingsRows: settings != null);
            var pages = new List<PadPanel> { panel };
            panel.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("UseTheEpicGamesLauncherRecommended"), Glyph = "\uE8AB",
                    Detail = launcher
                        ? "Easiest: takes over the launcher’s sign-in on this device, nothing to type. The launcher signs out."
                        : "Easiest: sign in to the Epic Games Launcher on this device first, then select this. The launcher signs out.",
                    Invoke = () => SignInEpicAsync(pages, settings, after, Legendary.TryImportLauncherLoginAsync,
                        "No Epic Games Launcher sign-in found. Sign in to the launcher first, or use Epic’s website.") },
                new PadRow { Label = L10n.Get("SignInOnEpicsWebsite"), Glyph = "\uE774", OpensPage = true,
                    Detail = L10n.Get("SignInOnEpicsWebsiteDescription"),
                    Invoke = () => OpenEpicWebSignIn(pages, settings, after) },
                new PadRow { Label = L10n.Get("SignInWithABrowserCode"), Glyph = "\uE8A7", OpensPage = true,
                    Detail = L10n.Get("SignInWithABrowserCodeDescription"),
                    Invoke = () => OpenEpicCodeSignIn(pages, settings, after) },
                new PadRow { Label = L10n.Get("Cancel"), Glyph = "\uE711", Invoke = () => panel.Back?.Invoke() },
            });
            PushSettingsPage(panel, L10n.Get("EpicGamesSignIn"), "Use the Epic Games Launcher’s sign-in, or sign in on Epic’s website.");
        }

        private bool _epicSigningIn;

        /// <summary>Runs one Epic sign-in method; on success closes the sign-in <paramref name="pages"/> that are still open.</summary>
        private async void SignInEpicAsync(List<PadPanel> pages, SettingsView? settings, Action? after, Func<Task<bool>> signIn, string failure, Action? failed = null)
        {
            if (_epicSigningIn) return;
            _epicSigningIn = true;
            try
            {
                ShowToast(L10n.Get("ConnectingEpicGames"), spinner: true, ms: 60000);
                _epicSignedIn = await signIn();
                if (!_epicSignedIn)
                {
                    ShowToast(failure, ms: 5000);
                    failed?.Invoke();
                    return;
                }
                for (int i = pages.Count - 1; i >= 0; i--)
                {
                    var page = pages[i];
                    bool onTop = settings != null ? ActiveSettings == settings && settings.ActivePage == page : _panels.Count > 0 && _panels[^1] == page;
                    if (onTop) page.Back?.Invoke();
                }
                ActiveSettings?.Refresh();
                _ = LoadOwnedAsync(force: true);
                ShowToast(L10n.Get("SignedInToEpicGamesSyncingYourLibrary"));
                after?.Invoke();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Epic] sign-in failed: {ex.GetType().Name}");
                ShowToast(L10n.Get("CouldnTConnectEpicGamesTrySigningInAgain"));
                failed?.Invoke();
            }
            finally { _epicSigningIn = false; }
        }

        private void OpenEpicWebSignIn(List<PadPanel> pages, SettingsView? settings, Action? after)
        {
            var panel = new PadPanel(PanelSide.Full, "Epic Games", L10n.Get("SignInOnEpicsWebsite"), settingsRows: settings != null);
            panel.List.Visibility = Visibility.Collapsed;
            pages.Add(panel);
            WebView2? web = null;
            web = AccountSignIn.EpicBrowser(code => SignInEpicAsync(pages, settings, after,
                () => Legendary.SignInWithCodeAsync(code), "Epic didn't accept the sign-in. Try again, or use the Epic Games Launcher.",
                failed: () => AccountSignIn.RestartEpicBrowser(web!)));
            panel.Extra = web;
            PushSettingsPage(panel, L10n.Get("SignInOnEpicsWebsite"), wide: true);
        }

        private void OpenEpicCodeSignIn(List<PadPanel> pages, SettingsView? settings, Action? after)
        {
            var codeBox = new PasswordBox
            {
                PlaceholderText = L10n.Get("EpicAuthorizationCode"),
                Margin = new Thickness(16, 0, 16, 16),
            };
            var panel = new PadPanel(PanelSide.Full, "Epic Games", L10n.Get("SignInWithABrowserCode"), settingsRows: settings != null) { Extra = codeBox };
            pages.Add(panel);
            panel.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("OpenEpicSignIn"), Glyph = "\uE8A7",
                    Detail = L10n.Get("OpenEpicSignInDescription"),
                    Invoke = async () =>
                    {
                        if (!await Windows.System.Launcher.LaunchUriAsync(new Uri(Legendary.LoginUrl)))
                            ShowToast(L10n.Get("EpicSignInPageOpenFailed"));
                    } },
                new PadRow { Label = L10n.Get("PasteCodeAndSignIn"), Glyph = "\uE77B", Invoke = () => SignInEpicAsync(pages, settings, after, async () =>
                    {
                        var code = await AccountSignIn.ReadEpicCodeAsync(codeBox.Password);
                        codeBox.Password = "";
                        return await Legendary.SignInWithCodeAsync(code);
                    }, "Epic couldn't accept that code. Open Epic sign-in to get a new one.") },
                new PadRow { Label = L10n.Get("Back"), Glyph = "\uE72B", Invoke = () => panel.Back?.Invoke() },
            });
            PushSettingsPage(panel, L10n.Get("SignInWithABrowserCode"), "Sign in in your browser, then paste the one-time authorization code here.");
        }

        private static string KeyState(string? key) => SettingsStore.Clean(key) == null ? "Not set" : "Set ✓";

        private static string AppVersion
        {
            get
            {
                var v = Windows.ApplicationModel.Package.Current.Id.Version;
                return $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
            }
        }

        private static bool StartupToXboxMode
        {
            get => Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\GamingConfiguration")?.GetValue("StartupToGamingHome") is int i && i != 0;
            set
            {
                using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\GamingConfiguration");
                k.SetValue("StartupToGamingHome", value ? 1 : 0, RegistryValueKind.DWord);
            }
        }

        // ── Text entry ──────────────────────────────────────────────────

        private void EditLaunchOptions(Game game)
        {
            var panel = _panels[^1];
            EditText(L10n.Get("LaunchOptions"), L10n.Get("LaunchOptionsHint"), GameLaunchOptions.Get(game), value =>
            {
                GameLaunchOptions.Set(game, value);
                panel.List.RefreshValues();
            });
        }

        private void EditText(string title, string hint, string? current, Action<string?> save, Func<string?, bool>? validate = null)
        {
            var box = new TextBox
            {
                Text = current ?? "",
                PlaceholderText = hint,
                FontSize = 18,
                Margin = new Thickness(16, 0, 16, 16),
                IsSpellCheckEnabled = false,
            };
            var p = new PadPanel(PanelSide.Full, L10n.Get("Enter"), title, settingsRows: true);
            p.Extra = box;
            p.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("TypeWithTheKeyboard"), Detail = L10n.Get("TapTheBoxToBringUpTheTouchKeyboard"), Glyph = "", Invoke = () => box.Focus(FocusState.Programmatic) },
                new PadRow { Label = L10n.Get("PasteFromClipboard"), Glyph = "", Invoke = async () =>
                    {
                        try
                        {
                            var data = Clipboard.GetContent();
                            if (data.Contains(StandardDataFormats.Text)) box.Text = (await data.GetTextAsync()).Trim();
                        }
                        catch (Exception ex) { DebugLogger.Log($"[Settings] paste failed: {ex.Message}"); }
                    } },
                new PadRow { Label = L10n.Get("Save"), Glyph = "\uE74E", Invoke = () =>
                    {
                        var value = SettingsStore.Clean(box.Text);
                        if (validate?.Invoke(value) == false) return;
                        save(value);
                        p.Back?.Invoke();
                        ShowToast(L10n.Get("Saved"));
                    } },
                new PadRow { Label = L10n.Get("Clear"), Glyph = "", Invoke = () => box.Text = "" },
                new PadRow { Label = L10n.Get("Cancel"), Glyph = "", Invoke = () => p.Back?.Invoke() },
            });
            PushSettingsPage(p, title, hint);
        }

        // ── Add a game / app ────────────────────────────────────────────

        private void OpenAddPicker(bool isApp)
        {
            string title = isApp ? "Add an app" : "Add a game";
            bool inSettings = ActiveSettings != null;
            var p = new PadPanel(PanelSide.Full, title, "Choose a program", settingsRows: inSettings);
            var browse = new PadRow { Label = L10n.Get("BrowseForAProgram"), Detail = L10n.Get("BrowseForAProgramDescription"),
                Glyph = "", Invoke = () => PickProgramFile(isApp) };
            p.List.SetRows(new[]
            {
                browse,
                PadRow.Section(L10n.Get("InstalledPrograms")),
                new PadRow { Label = L10n.Get("LookingForInstalledPrograms"), Enabled = false },
            });
            PushSettingsPage(p, title);

            _ = Task.Run(ManualLibrary.FindInstalledPrograms).ContinueWith(t => DispatcherQueue.TryEnqueue(() =>
            {
                var already = ManualLibrary.Entries.Select(e => e.LaunchTarget).ToHashSet(StringComparer.OrdinalIgnoreCase);
                // A Steam shortcut to a Steam game that's installed is already in the library as that game.
                foreach (var g in LibraryService.Games.Where(g => g.Source == GameSource.Steam))
                    already.Add("steam://rungameid/" + g.SourceId);
                var rows = new List<PadRow>
                {
                    browse,
                    PadRow.Section(L10n.Format("InstalledPrograms0", t.Result.Count)),
                };
                foreach (var prog in t.Result)
                {
                    bool added = already.Contains(prog.Target);
                    bool steamShortcut = prog.Group == ManualLibrary.SteamShortcutGroup;
                    rows.Add(new PadRow
                    {
                        Label = prog.Name,
                        Detail = added ? "Already in your library" : steamShortcut ? "Steam shortcut · starts through Steam, with your Steam Input setup" : prog.Group,
                        PreviewDetail = $"{prog.Group}\n{prog.Target}",
                        Glyph = prog.Kind == LaunchKind.Aumid ? "" : "",
                        Enabled = !added,
                        Invoke = () => AddProgram(prog.Name, prog.Kind, prog.Target, isApp),
                    });
                }
                p.List.SetRows(rows, focus: inSettings ? 0 : 2);
            }), TaskScheduler.Default);
        }

        /// <summary>Pick a program or shortcut with File Explorer's picker (the folder browser is the fallback).</summary>
        private async void PickProgramFile(bool isApp)
        {
            if (DeviceProfile.IsLivingRoom)
            {
                OpenFileBrowser(isApp, null);
                return;
            }
            try
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker
                {
                    SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder,
                    ViewMode = Windows.Storage.Pickers.PickerViewMode.List,
                    CommitButtonText = isApp ? "Add app" : "Add game",
                };
                foreach (var type in new[] { ".exe", ".lnk", ".url", ".bat", ".cmd" }) picker.FileTypeFilter.Add(type);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                var file = await picker.PickSingleFileAsync();
                if (file == null) return; // cancelled
                var path = file.Path;
                var ext = Path.GetExtension(path).ToLowerInvariant();
                string name = Path.GetFileNameWithoutExtension(path);
                if (ext == ".exe")
                {
                    var product = FileVersionInfo.GetVersionInfo(path).ProductName;
                    if (!string.IsNullOrWhiteSpace(product)) name = product.Trim();
                }
                if (ext == ".url" && ManualLibrary.SteamUrl(path) is string steam)
                    AddProgram(name, LaunchKind.Uri, steam, isApp);
                else
                    AddProgram(name, LaunchKind.Exe, path, isApp);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Manual] file picker failed: {ex.Message}");
                OpenFileBrowser(isApp, null);
            }
        }

        private void AddProgram(string name, LaunchKind kind, string target, bool isApp)
        {
            LibraryService.AddManual(name, kind, target, isApp);
            CloseAllPanels();
            // Show it where it landed.
            _pendingLibraryRail = isApp ? RailKind.Apps : RailKind.Installed;
            _libraryDirty = true;
            ShowTab(Tab.Library);
            ShowToast($"Added {name} to {(isApp ? "Apps" : "Games")}");
        }

        /// <summary>Controller-friendly folder browser: drives → folders → .exe files.</summary>
        private void OpenFileBrowser(bool isApp, string? folder)
        {
            bool inSettings = ActiveSettings != null;
            var rows = new List<PadRow>();
            if (folder == null)
            {
                foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady))
                    rows.Add(new PadRow { Label = drive.Name.TrimEnd('\\'), Detail = drive.VolumeLabel,
                        PreviewDetail = drive.RootDirectory.FullName, OpensPage = inSettings,
                        Glyph = "", Invoke = () => OpenFileBrowser(isApp, drive.RootDirectory.FullName) });
            }
            else
            {
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(folder).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        var attrs = File.GetAttributes(dir);
                        if ((attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        var path = dir;
                        rows.Add(new PadRow { Label = Path.GetFileName(dir), PreviewDetail = path, OpensPage = inSettings,
                            Glyph = "", Invoke = () => OpenFileBrowser(isApp, path) });
                    }
                    foreach (var path in Directory.EnumerateFiles(folder).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        string extension = Path.GetExtension(path).ToLowerInvariant();
                        if (extension is not (".exe" or ".lnk" or ".url" or ".bat" or ".cmd")) continue;
                        if ((File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        var product = extension == ".exe" ? FileVersionInfo.GetVersionInfo(path).ProductName : null;
                        var name = string.IsNullOrWhiteSpace(product) ? Path.GetFileNameWithoutExtension(path) : product.Trim();
                        var steam = extension == ".url" ? ManualLibrary.SteamUrl(path) : null;
                        rows.Add(new PadRow { Label = Path.GetFileName(path), Detail = L10n.Get("AddAs") + name + "\"",
                            PreviewDetail = L10n.Format("AddAs01", name, path), Glyph = "",
                            Invoke = () => AddProgram(name, steam == null ? LaunchKind.Exe : LaunchKind.Uri, steam ?? path, isApp) });
                    }
                }
                catch (Exception ex)
                {
                    rows.Add(new PadRow { Label = L10n.Get("CanTOpenThisFolder"), Detail = ex.Message, Enabled = false });
                }
                if (rows.Count == 0) rows.Add(new PadRow { Label = L10n.Get("NothingToAddHere"), Enabled = false });
            }
            var p = new PadPanel(PanelSide.Full, isApp ? "Add an app · browse" : "Add a game · browse", folder ?? "This device", settingsRows: inSettings);
            p.List.SetRows(rows);
            p.SetHints(("A", L10n.Get("OpenAdd")), ("B", L10n.Get("Up")));
            string location = folder == null ? "Browse" : Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
            if (string.IsNullOrEmpty(location)) location = folder!;
            PushSettingsPage(p, location, folder);
        }
    }
}
