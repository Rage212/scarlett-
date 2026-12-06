# Scarlett Falcon development status

The active branch is `enhanced-sleep-experimental`. The published baseline is 0.2.4 Experimental. The 0.3.0 work is in progress and should remain unpublished until the combined Windows build has passed validation.

## Library checkpoint

The existing sidebar contains Installed, All games, Favourites, Recently played, Storefronts and Custom collections. Apps, Downloads and Hidden are still available. Storefronts and collections expand with A or a tap. The top navigation still uses LB/RB. Use LT/RT to change library sections, D-pad left to enter the sidebar from the grid and D-pad right to return to the grid.

The library sort and filter panel controls logo badges, sidebar counts, search scope, per-store installed filtering, visibility and storefront order. Use a game's Options menu to add it to favourites or an existing collection. The library still uses its existing storefront detection, grouped title model, per-copy launch entries, artwork cache and play statistics.

Windows validation remains open. Use a library with an Epic entitlement and the same title installed through Steam to check the Epic installed-only filter. Verify focus, touch scrolling, category expansion, retained section after restart and storefront icons with both the original and a custom theme. Test a library with enough storefront and collection rows to require scrolling at the Ally X display scale.

## Auto TDP checkpoint

There is a first opt-in implementation for recognised ROG Xbox Ally X and X20 models when Scarlett manages power and PresentMon is ready. Profile settings live under a game's Options → Power limits. Battery and plugged-in profiles each have a target FPS and wattage range. Auto TDP shares one PresentMon capture with the HUD, uses the presenting game's foreground PID, and returns to the existing static power profile when telemetry is unavailable or the game loses focus. Adjusting a game's fixed power limit disables its adaptive profile for that power source.

Test with frame generation off. PresentMon observes application Present calls, and this implementation cannot reliably separate all in-game or third-party frame generation. Scene transitions, frame pacing, the thermal sensor, power source changes and fallback behaviour all require physical validation.

On the Ally X, record a fixed-limit baseline in a repeatable game scene, then enable a narrow Auto TDP range on battery. Compare game FPS, frame times, watts and temperatures for several minutes. Repeat plugged in with an independently configured profile. Verify a fixed power adjustment stops Auto TDP, then test overlay focus changes, closing a game, suspend and wake, and missing telemetry. Do not deliberately overheat the device. Check `LaunchTrace.log` for applied limit changes.

## Performance HUD checkpoint

Settings → Overlay includes a HUD opacity control and a selectable frame-time graph in each style. Command Center can toggle the graph. The graph uses the recent frames from Scarlett's shared PresentMon capture and requires its existing Windows permission setup. It shows 30 and 60 FPS reference lines, with spikes capped visually at 50 ms. Position, size, existing metrics and saved style keys are retained.

On the Ally X, enable the graph with FPS hidden and confirm it still receives frame times. Test varying the frame limit, changing opacity with a custom theme, opening Quick Access, returning to Scarlett and resuming a game. Verify smooth frame pacing and compare overlay overhead with and without the graph.

## Enhanced Sleep diagnostics checkpoint

The sleep diagnostics page records the 30 most recent display-off intervals, battery readings at both ends, whether a Windows suspend notification arrived after display-off, and available game or controller recovery timings. It can export the saved observations as JSON. It does not change the sleep or Quick Resume policy. The drain estimate covers screen-off time and is shown only when both endpoint readings indicate discharge and the interval lasts at least 15 minutes. Windows SleepStudy is required to verify low-power residency.

For physical validation, record a charger-disconnected power-button cycle in a game and a separate display-off interval without a game. Compare the observation with SleepStudy and the launch trace. Verify duplicate notifications produce one observation, wake and controller times are recorded where applicable, and the JSON export works. Repeat with a lock screen and with AC connected.

## Download and Sleep checkpoint

The existing Downloads page offers a display-off session for Scarlett-managed Steam and Xbox downloads. It retains existing progress, speed and ETA reporting and requests Windows system and execution availability for up to one hour. Plugged-in power is required by default. When battery operation is enabled, the mode ends at 25 percent. Waking the display, pausing a job, errors, queue changes and the thermal guard also end the session. On completion, it releases its power requests so Windows can apply its normal sleep policy. Shutdown is an explicit per-session option.

The Ally X and its Windows power policy still need physical validation. Confirm a managed job keeps making progress with the display off, that a wake or cancellation clears Scarlett's entries in `powercfg /requests`, and that a failed job never triggers shutdown. The mode does not track transfers started outside Scarlett. Hibernation is pending.

## Plugin catalogue checkpoint

The existing repository catalogue now supports search by name, description, ID and category. Entries are grouped by the capability they expose. The details page shows both versions and the required permission before confirmation. Install and update still require a separate enable action.

The manifest format remains API 1. Screenshots, dependency resolution, package signatures and executable plugins are pending. Start with the [declarative plugin documentation](docs/plugin-development.md) and the bundled example entries.

## Appearance checkpoint

Themes and Appearance includes a library card size setting with compact, original and large layouts. It uses the existing virtualised grid and saved preferences. Reset Appearance restores the original size. The colourway resources and startup dictionary sequence are unchanged.

Verify focus and scrolling at each size with controller and touch, including a window resize and a saved custom colourway. The existing theme JSON format still exports colours. Complete appearance profiles and media customisation are pending.

## Quick Access checkpoint

Quick Access can open the launcher page for a recently played title from home or from Game → More. It uses the existing per-copy launch options and leaves the actual launch decision in the game page. Plugin settings can reorder pinned tabs for the overlay's LB/RB sequence.

Test both routes with the launcher running in Windows Xbox Mode. Confirm opening a game page uses the existing launcher and preserves the ability to return to the prior game. Test tab ordering with at least two pinned plugins.

## Controller profiles checkpoint

Settings → Controller can import and export validated version 1 JSON profiles for the selected default or per-game map. Files carry keyboard bindings, hardware remaps and trigger ranges without game identifiers or paths. A per-game profile exports explicit overrides. Import requires confirmation before replacing that scope and uses the existing mapping service to apply settings.

On the Ally X, export the default map, import it into a test game's map and verify bindings, back buttons and triggers where supported. Verify the default still applies after closing the game and that invalid files leave settings intact. Custom gestures, radial menus, joystick and gyro configuration, and community distribution are pending.

## Roadmap

1. Validate the library checkpoint on Windows and verify large-library scrolling, artwork behaviour and cross-store launches on device.
2. Validate Auto TDP bounds, telemetry fallback and power restoration on the Ally X before tuning the policy.
3. Expand verified hardware controls and shared monitoring, then wire the performance HUD and per-game profiles to those services.
4. Expand appearance settings and validate packaged startup with default, valid custom and invalid persisted profiles.
5. Validate the bounded display-off session with managed Steam and Xbox downloads. Investigate hibernation and external launcher signals separately.
6. Extend the declarative plugin catalogue and document its versioned permissions. Evaluate a restricted process boundary for executable plugins separately.
7. Extend supported controller mapping and verify conflict handling on the Ally X.
8. Add sleep observability without changing suspension or recovery policy. Compare the dashboard with Windows sleep diagnostics.
9. Extend the native overlay using the shared services and profile data. Verify game focus and controller restoration.
10. Complete stability and performance validation, then build and smoke-test the signed Windows x64 packages. Publish only when the combined release is ready for Update Now.

Branch pushes package and smoke-test checkpoints. The library checkpoint passed packaging and the hosted smoke job in [Windows CI](https://github.com/Rage212/scarlett-/actions/runs/47656897175). It used a temporary certificate. Verify client launch and the installed-certificate upgrade path separately. To publish a validated new version, dispatch the Build workflow on this branch with “Publish a new validated experimental version” selected. Publish with the existing compatible certificate configured in the repository Actions secrets `FORK_SIGNING_PFX_BASE64` and, if needed, `FORK_SIGNING_PFX_PASSWORD`.

The local suite passes 176 tests and the translation validator passes. The latest full Windows build result should be recorded before extending the features further. The smoke job annotates whether Windows hosted CI reached packaged startup and in-place upgrade. Check its annotations and treat a Windows Server baseline skip as unverified. Then validate the graph on device and extend the supported performance controls and HUD using the existing Command Center metrics.

## Windows checkpoint validation

[Windows CI](https://github.com/Rage212/scarlett-/actions/runs/47659211538) packaged the app and widget at checkpoint `2f98c13`, opened the installer UI and verified a signed upgrade from 0.2.1.0 to 0.2.4.0. The upgrade relaunched Scarlett, updated the widget and preserved seeded test preferences. The hosted test certificate does not establish signing continuity on an existing Ally X installation.

Settings → Overlay and Command Center can select dedicated GPU memory in a HUD style. The reading uses Windows GPU Adapter Memory counters, aggregates dedicated usage across adapters and skips the metric when unavailable. Shared memory and per-game GPU allocations are outside this reading. Validate it on the Ally X against Task Manager while a game is running and compare HUD overhead with the metric enabled and disabled.


## Blades expansion — approved scope and next checkpoints

Keep all work on feature/blades-layout, protect Classic and Enhanced Sleep, and use branch CI without publishing. The following are separate checkpoints, not claims of completed features.

1. Complete theme packs: versioned data-only profiles for colours, fonts, backgrounds, sounds, animations and layouts; validate assets and retain Classic fallback.
2. Advanced controller controls: button chords, long presses, radial menus and capability-gated gyro/dead-zone configuration; retain existing maps.
3. Remote Play hub: detect installed supported Moonlight, Xbox and PlayStation streaming clients; launch through documented routes, no bundled credentials.
4. Save manager: opt-in local versioned backups, explicit supported save paths, restore preview, conflicts and optional cloud sync; never overwrite live saves silently.
5. Game compatibility profiles: suggested settings with provenance, opt-in changes and rollback; avoid arbitrary config writes.
6. Storage manager: inspect free space and installed game locations; move titles only through supported storefront mechanisms with verification.
7. External download tracking: read supported launcher status without duplicating or interfering with their download queues.
8. Custom startup experience: opt-in Scarlett splash/sound and safe media formats, not modification of Windows boot files.
9. Docked mode: independently detect display/power changes and apply saved profiles with revert/restore; do not equate AC power alone with docking.
10. Plugin expansion: external catalogues, package integrity and explicit permissions; executable extensions require a separately reviewed isolation boundary.
11. Ally RGB: joystick-ring colour, brightness, supported effects, off, theme matching and per-game profiles. Identify the exact controller model and supported Windows lighting interface (LampArray or verified ASUS backend); avoid writing arbitrary HID reports, avoid conflict with Armoury Crate and Dynamic Lighting, restore after resume only when supported. Not implemented yet.
12. Frame limiter: first checkpoint adds experimental global AMD ADLX Frame Rate Target Control in Settings → Graphics. It checks the single-GPU driver capability, reports rejection, uses the driver's supported range and reads back changes. Auto TDP remains separate. Validate actual frame pacing in a supported game on the Ally X; some drivers or graphics modes do not support FRTC. Per-game profiles, quick-access controls and an optional verified fallback such as RTSS are pending. No hardware or Windows runtime verification yet.

First pass must validate Blades navigation and packaged startup, then verify supported AMD FPS enforcement on physical hardware. Do not publish until tested.

### Expansion checkpoint 2 (unvalidated)
Settings now contains Remote Play (discovers matching installed Windows clients, opens them via their registered app identity or Start menu shortcut), Storage and backups (drive free space, installed-game counts by drive, manual timestamped ZIP of a selected save folder), Ally RGB lighting (foreground Windows LampArray static colour and brightness on a recognized Ally with one available ASUS game-controller lamp array; ambiguous devices are refused), and Startup experience (opt-in existing Windows UI startup sound).
These are limited first versions. Verify packaging and controller focus, actual ring response on the Ally X, loss of lighting control when unfocused, backup ZIP contents, and installed Remote Play client activation. Independent rings, effects, wake/per-game RGB, cloud synchronization and restore, storefront moves and boot animation remain open. No hardware writes are attempted automatically on startup.

### Expansion checkpoint 3 (unvalidated)
Version 0.2.8.0 for both packages. Appearance profiles use a separate versioned JSON format with validated palette, card size and UI/startup sound preferences. Import requires confirmation and does not switch layouts or access external media. Plugins can now be imported from a user-selected API 1 manifest, reuse the permission and version checks, and start disabled. Executable plugins, signature verification and automatic external repository feeds remain pending.
