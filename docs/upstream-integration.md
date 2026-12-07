# Upstream integration — target 0.2.10 (not ready for release)

Upstream: Eltarras/scarlett 616a725d683d51117a3fc9f9f726a621c9559fd3
Fork baseline: 2777ad74bcfe0414926d143e9d9d59ef9ccce662
Merge base: 6a803a95163665e96925b63db61d24a7634818b6

This intermediate branch imports 246 paths changed only upstream, retaining all fork-only changes and the fork versions of 47 overlapping paths until reviewed. This is NOT a finished merge; it may not compile. Do not publish or install it.

## Required reconciliation
- [ ] CHANGELOG.md
- [ ] README.md
- [ ] Scarlett.Tests/LibraryCatalogTests.cs
- [x] Scarlett.Tests/Scarlett.Tests.csproj (source reconciliation; validation pending)
- [ ] Scarlett/App.xaml.cs
- [x] Scarlett/Controls/CoverGrid.xaml (source reconciliation; validation pending)
- [ ] Scarlett/Controls/PadList.cs
- [ ] Scarlett/Controls/PadPanel.cs
- [ ] Scarlett/Controls/SettingsView.cs
- [ ] Scarlett/MainWindow.xaml
- [ ] Scarlett/MainWindow.xaml.cs
- [x] Scarlett/Models/ScarlettSettingsData.cs (source reconciliation; validation pending)
- [ ] Scarlett/Models/SuspendedGame.cs
- [x] Scarlett/Package.appxmanifest (source reconciliation; validation pending)
- [ ] Scarlett/Pages/ShellPage.ControllerMaps.cs
- [ ] Scarlett/Pages/ShellPage.Focus.cs
- [ ] Scarlett/Pages/ShellPage.GameMenu.cs
- [ ] Scarlett/Pages/ShellPage.HomeQuickResume.cs
- [ ] Scarlett/Pages/ShellPage.Library.cs
- [ ] Scarlett/Pages/ShellPage.LivingRoom.cs
- [ ] Scarlett/Pages/ShellPage.OverlaySettings.cs
- [ ] Scarlett/Pages/ShellPage.Panels.cs
- [ ] Scarlett/Pages/ShellPage.Settings.cs
- [ ] Scarlett/Pages/ShellPage.xaml
- [ ] Scarlett/Pages/ShellPage.xaml.cs
- [ ] Scarlett/Program.cs
- [x] Scarlett/Scarlett.csproj (source reconciliation; validation pending)
- [ ] Scarlett/Services/AmdGraphics.cs
- [ ] Scarlett/Services/CommandCenterBridge.cs
- [ ] Scarlett/Services/Downloads/DownloadManager.cs
- [ ] Scarlett/Services/FpsService.cs
- [ ] Scarlett/Services/GameControllerMapping.cs
- [ ] Scarlett/Services/GameSession.cs
- [ ] Scarlett/Services/Library/LibraryCatalog.cs
- [ ] Scarlett/Services/OverlayService.cs
- [ ] Scarlett/Services/Power/ArmouryCrateServices.cs
- [ ] Scarlett/Services/Power/PowerService.cs
- [ ] Scarlett/Services/PowerActions.cs
- [ ] Scarlett/Services/QuickResume.cs
- [ ] Scarlett/Services/SettingsStore.cs
- [ ] Scarlett/Services/UpdateCheck.cs
- [x] Scarlett/Strings/en-US/Resources.resw (source reconciliation; validation pending)
- [x] Scarlett/Strings/zh-CN/Resources.resw (source reconciliation; validation pending)
- [ ] ScarlettWidget/MainPage.xaml.cs
- [ ] ScarlettWidget/Package.appxmanifest
- [ ] Scarlett.Tests/EnhancedSleepTests.cs
- [ ] Scarlett/Services/AllyLighting.cs

Preserve fork package identities, signer, verified experimental updater, Classic and Blades layouts, FPS presets in Quick Access > Display, themes, plugins, Auto TDP, controller profiles, backups, remote play, library enhancements, existing sleep mode and diagnostics. Integrate upstream sleep, RGB, controller, emulator, storefront, launch fixes, performance and Lossless Scaling with safe settings migration. Test Y for Steam attention and automatic game launcher foreground handoff separately. Keep 0.2.9 available. Version next release 0.2.10 (0.2.10.0 manifests); run Windows build, tests and smoke before release. Validate Ally UI and hardware separately.

## Integration validation

The integration-only workflow runs unit tests, app compilation and widget compilation as separate jobs. It has contents-read permission only and does not sign or publish packages. Failures must be resolved before promotion to a release branch.

## Experimental checkpoint release

The owner authorized publication of an experimental 0.2.10 installer after the existing signed packaging, unit test and installer upgrade smoke gates pass. The integration branch may publish that version, without moving the working Blades branch. Hardware testing and full upstream feature parity remain outstanding. The new sleep engine is opt-in and restart-bound; the original remains default.
