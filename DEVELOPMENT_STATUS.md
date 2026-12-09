# Scarlett Studio Preview

## Baseline and branch

The pinned baseline is official Scarlett v0.2.2, commit `46ddb9eb235d9aa06cdf77035eb7b5793bde609f`. GitHub reported v0.2.2 as the latest upstream release on 9 December 2026. Development is on `Rage212/scarlett-:appearance-studio-v0.2.2`. The [baseline Windows build](https://github.com/Rage212/scarlett-/actions/runs/48310121388) passed the existing suite and built the WinUI app and UWP widget. The baseline Linux run passed 1,604 tests and failed 19 Windows ACL and path-dependent cases. The current Linux suite passes 1,612 with the same 19 baseline failures. All eight Studio tests pass.

## Architecture audit

Upstream has shared `Palette`, `Tokens`, `TokenResources` and widget-compatible `SharedTokens`. It already supports Home tile themes and layouts, multiple Settings layouts, user accent and focus swatches, per-game artwork, and a virtualized CoverGrid. The controller uses the shared PadList and SettingsView navigation. Quick Access and Game Bar have distinct rendering paths. Some XAML bindings and code-created brushes capture a colour when constructed. Live Studio surface updates are wired to shared resources; broader token coverage remains to be verified.

## First Studio checkpoint

Open Settings → Appearance Studio → Edit appearance. This checkpoint provides seven dark-side presets, four independently editable colours, basic/advanced presentation, search and changed controls, a reversible draft, comparison, undo/redo, named saved profiles, profile management, bounded versioned JSON import/export, three Library densities, and a motion adjustment. Dark-surface validation respects the contrast needs of existing light foreground text. The original settings store is separate. Corrupt Studio preferences use the previous valid file when available and the upstream appearance otherwise.

The CI preview has a distinct app and widget identity and an ephemeral preview signer. Its in-app update and repair actions do not fetch upstream installers. The preview launches without requesting an Xbox Mode switch. See [the installation and test procedure](docs/appearance-studio-testing.md).

## Second Studio checkpoint

Home profiles can set tile art, Quick Resume placement, and recent-game count independently of base Home preferences. Focus-ring width and corners apply to Home and the Library grid. New preview installations start with Aurora. Studio also offers static Home and Library wallpaper with fit/fill and bounded intensity, plus portable ZIP bundles with a single validated PNG or JPEG. The [second Windows build](https://github.com/Rage212/scarlett-/actions/runs/48312155886) packaged the app and widget. Its smoke step hit a malformed workflow path before running the launch script. The path is corrected on the branch. The new smoke script uses the original installer’s developer deployment setup on the disposable runner, restores the runner policy afterward, and annotates failures directly.

## Third Studio checkpoint

Profiles also include position, size and background opacity for the existing performance HUD, plus a master interface sound volume. Command Center receives the resolved accent and focus colours through its existing state link. Settings use shared panel brushes. Wallpaper previews display a thumbnail in the editor. The update settings page identifies the preview package and omits controls that require a release feed.

## Verified Windows preview

[Windows CI for `b338b6d`](https://github.com/Rage212/scarlett-/actions/runs/48318272082) passed the tests and built the signed [Scarlett Studio Setup x64](https://github.com/Rage212/scarlett-/actions/runs/48318272082/artifacts/16294285564). The hosted runner preconfigured preview certificate trust and Developer Mode, ran the setup executable, verified installation of both packages, and opened Scarlett with fresh settings, a saved profile, and corrupt appearance data. The normal Windows approval flow and Xbox Ally X testing remain pending.

[Windows CI](https://github.com/Rage212/scarlett-/actions/runs/48313700152) passed the full test suite and built the app and widget for `cbb2bac`. The hosted runner installed both MSIX packages and Scarlett signalled that its shell opened with fresh settings, a saved custom appearance, and corrupt appearance data. This exercise did not interact with the Appearance Studio controls or perform an upgrade of an existing installed Scarlett. The [x64 preview packages](https://github.com/Rage212/scarlett-/actions/runs/48313700152/artifacts/16291617706) and [hosted desktop captures](https://github.com/Rage212/scarlett-/actions/runs/48313700152/artifacts/16290424646) are available as Actions artifacts. Existing workflow and xUnit deprecation/analyzer warnings remain.

## Next checkpoint

Verify the editing controls and input focus in the packaged app on the Ally X. Extend module reordering and carry more Studio tokens into Quick Access. Verify widget colour changes and extend the backdrop gradient tokens. Profile startup and scrolling against the pinned upstream build on the same device.

Still open are broader typography and controller geometry, complete presets including a verified Light theme, Home module reordering, list and detail layout variants, Studio-specific per-title artwork controls, rotating wallpaper and video, audio, multi-asset bundles, overlay layout and HUD controls, screenshots, and physical Xbox Mode and game/sleep checks. No existing-install upgrade or public release is planned until the preview is validated and the user approves the release.
