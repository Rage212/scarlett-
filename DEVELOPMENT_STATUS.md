# Scarlett Falcon development status

The active branch is `enhanced-sleep-experimental`. The published baseline is 0.2.4 Experimental. The 0.3.0 work is in progress and should remain unpublished until the combined Windows build has passed validation.

## Library checkpoint

The existing sidebar contains Installed, All games, Favourites, Recently played, Storefronts and Custom collections. Apps, Downloads and Hidden are still available. Storefronts and collections expand with A or a tap. The top navigation still uses LB/RB. Use LT/RT to change library sections, D-pad left to enter the sidebar from the grid and D-pad right to return to the grid.

The library sort and filter panel controls logo badges, sidebar counts, search scope, per-store installed filtering, visibility and storefront order. Use a game's Options menu to add it to favourites or an existing collection. The library still uses its existing storefront detection, grouped title model, per-copy launch entries, artwork cache and play statistics.

Windows validation remains open. Use a library with an Epic entitlement and the same title installed through Steam to check the Epic installed-only filter. Verify focus, touch scrolling, category expansion, retained section after restart and storefront icons with both the original and a custom theme. Test a library with enough storefront and collection rows to require scrolling at the Ally X display scale.

## Roadmap

1. Validate the library checkpoint on Windows and verify large-library scrolling, artwork behaviour and cross-store launches on device.
2. Inventory existing FPS telemetry, power profiles, thermal guards and device capabilities. Develop Auto TDP's testable control policy before connecting it to hardware writes.
3. Expand verified hardware controls and shared monitoring, then wire the performance HUD and per-game profiles to those services.
4. Expand appearance settings and validate packaged startup with default, valid custom and invalid persisted profiles.
5. Investigate reliable download signals and implement safely bounded display-off sessions with cleanup on every exit path.
6. Extend the declarative plugin catalogue and document its versioned permissions. Evaluate a restricted process boundary for executable plugins separately.
7. Extend supported controller mapping and verify conflict handling on the Ally X.
8. Add sleep observability without changing suspension or recovery policy. Compare the dashboard with Windows sleep diagnostics.
9. Extend the native overlay using the shared services and profile data. Verify game focus and controller restoration.
10. Complete stability and performance validation, then build and smoke-test the signed Windows x64 packages. Publish only when the combined release is ready for Update Now.

Branch pushes package and smoke-test checkpoints. To publish a validated new version, dispatch the Build workflow on this branch with “Publish a new validated experimental version” selected.

The next task is to inspect the library checkpoint's Windows build and fix any compilation or startup regressions before starting Auto TDP.
