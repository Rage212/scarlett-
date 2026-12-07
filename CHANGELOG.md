# Changelog

All notable changes to Scarlett are listed here. Versions follow [Semantic Versioning](https://semver.org);
release tags are `v<version>` (for example `v0.1.0`), which the in-app update check reads.

## 0.2.10 (2026-12-07)

Experimental integration checkpoint. 0.2.9 remains available as a fallback.

- Rework Blades Home and Library into list-and-detail layouts; sculpted full-height rails, integrated Settings, retro menu surfaces, Friends panels, storefront shelf framing, download and game action styling.
- Import upstream 0.2.0 source and reconcile package identities, settings schema, manifest features, asset references, translations and test project references. Reconcile controller and power APIs, downloads, lighting, emulator catalog, settings navigation and display state.
- Keep the existing signed update identity and Classic dashboard. The signed release workflow must pass build, tests and installer upgrade smoke checks. Ally visual/hardware checks remain outstanding; the new power-button sleep engine is opt-in, and original sleep remains the default. This is not full upstream feature parity.

## 0.2.9 (2026-12-06)

- Extend the curved blade rail to the full screen height and keep profile, status and footer hints between the blade stacks.
- Match the active blade background colour, constrain dashboard artwork and content, and measure labels before rotation so longer names fit.
- Add Unlimited, 30, 40, 60, 90 and 120 FPS presets (subject to exact driver support) to Quick Access > Display and Graphics settings.
- Enable the signed Blades experimental release path after the Windows build and installer smoke test. Ally UI and driver verification remain pending.

## 0.2.8 (2026-12-06)

Blades experimental checkpoint.

- Driver-level AMD frame-rate target control, where the graphics driver supports it.
- Experimental Ally controller RGB colour and brightness via Windows LampArray; foreground access only.
- Remote Play client discovery, drive usage overview and opt-in local save ZIP backups.
- Optional launcher startup sound, shareable appearance profiles and local declarative plugin import.
- Hardware and runtime validation pending; not a published release.

## 0.2.7 (2026-12-06)

- Serialize blade navigation and retain the Settings visual tree between tabs.
- Add transition diagnostics and retro metallic blade styling.
- Experimental; visual and crash validation pending.

## 0.2.6 (2026-12-06)

- Add optional animated Blades dashboard with embedded Settings and Classic fallback.
- Increment both package versions for in-place installation. Experimental UI validation pending.

## 0.2.5 (2026-12-06)

- Organize the library sidebar into storefronts, favourites, recently played games, and custom collections. Add adjustable library card sizes.
- Add opt-in Auto TDP profiles for supported Xbox Ally X models, frame-time graphs, HUD opacity, and dedicated GPU memory telemetry where available.
- Add Enhanced Sleep observations and a bounded display-off mode for Scarlett-managed Steam and Xbox downloads.
- Add searchable plugins, pinned overlay tab ordering, Quick Access recents, and controller profile import and export.
- Experimental checkpoint. Ally X hardware validation is pending.

## 0.2.4 (2026-12-06)

- Route the Xbox and supported Command Center buttons to Scarlett Quick Access, including from Home.
- Pin enabled plugins to the overlay tab strip. Add a Lossless Scaling launcher that opens the installed app's settings through Steam.

## 0.2.3 (2026-12-06)

- Extend Scarlett’s standalone in-game overlay with handheld controller shortcuts, system actions, and a Plugins tab.
- Add a declarative repository plugin catalogue with permission review and safe mode.

## 0.2.2 (2026-12-06)

- Add Update Now, download progress, and a signed in-place installer that reopens Scarlett automatically.
- Keep Scarlett open until the verified installer is ready to deploy the new package.

## 0.2.1 (2026-12-06)

- Declare default theme brushes in application XAML and apply saved colours after the main window loads.
- Record WinUI bootstrap stages and startup exceptions in the launch trace.

## 0.2.0 (2026-12-05)

- Add live colourways, custom palettes, and validated JSON theme import and export.
- Add stable and experimental updates from the Rage212 fork using separately signed packages.

## 0.1.9 (2026-12-05)

- **Living-room PCs.** Scarlett runs full-screen on a TV or monitor with an Xbox-compatible controller or a
  keyboard. Choose **Living-room PC** in setup, under **Settings → Device → Device profile**, or with
  **Use as living-room PC** on the Xbox mode setup screen. **Settings → System → Start Scarlett at sign-in**
  opens it automatically.
- **A menu button for living-room PCs.** Press **View + Menu** together to open the in-game menu or get back
  to Home. **Settings → In game → Menu button** switches that to a tap of the Xbox button. On a keyboard,
  **Ctrl + Shift + M** does the same and **Ctrl + Shift + H** goes straight to Home. While Scarlett is running
  it turns off the Windows Game Bar shortcut on that button, and puts it back when it closes.
- **Interface size.** On a living-room PC Scarlett sizes its screens to fit the display, including ultrawide
  monitors, whatever the resolution or Windows scaling. **Settings → System → Interface size** makes everything
  larger or smaller on any device.
- **Keyboard navigation.** Arrow keys, Enter or Space, Esc, Q / E, Page Up / Page Down, M and V stand in for
  the controller.
- **Quick Settings and running games on a living-room PC.** **System → Quick Settings** chooses the audio
  output and the launcher's display, connects to Wi-Fi and pairs Bluetooth devices. **System → Running games**
  returns to a game, asks it to close, or force closes it. Supported store checkout links can be scanned with
  a phone.
- **Display and power on a living-room PC.** The in-game **Display** tab changes the resolution or refresh
  rate on the display the game is running on, and an unconfirmed change reverts after 15 seconds. The Command
  Center widget no longer changes the display there. Windows manages power: an Ally switched to the
  Living-room PC profile hands power control back to Armoury Crate.
- **Language.** **Settings → System → Language** picks Scarlett's language, or follows Windows. Scarlett is now
  available in Simplified Chinese, translated by [TigerBeanst](https://github.com/TigerBeanst).
- **Experimental support for the Lenovo Legion Go, Legion Go 2 and Legion Go S.** With Scarlett control on,
  Scarlett sets per-game power limits in place of Legion Space and uses Legion L for the Library and Legion R
  for the in-game menu. Setup and Settings → Controller show a drawing of the device. Not yet confirmed on a
  Legion Go: Legion Space stays in charge unless you choose Scarlett control. If you own one, see the
  [call for testers](https://github.com/Eltarras/scarlett/issues/11).
- Setup's device list puts **Living-room PC** and **Another handheld** on top, followed by every ROG Ally and
  Legion Go model, so a handheld that isn't recognized can still be picked. Other handhelds, including
  ONEXPLAYER and MSI Claw models, use **Another handheld**; their own setups are planned for a future update.
- A controller that isn't part of the device is shown as a line drawing of the Xbox Wireless Controller in
  setup and Settings → Controller.
- In-game menu fixes: the game picker fits short screens, the settings list fits the window, the performance
  overlay hides behind the menu, and game cards fall back to downloaded artwork.
- **Settings → About → Recent log** shows and copies the latest log entries. **Settings → Updates → Repair
  Scarlett** downloads the latest verified installer again.

## 0.1.8 (2026-12-04)

- Fix ROG Xbox Ally X20 performance control. Scarlett now recognizes the X20 and any later revision, including
  when Windows reports the maker only on the motherboard. X20 power limits now apply exactly as set, like on
  the Xbox Ally X: 0.1.7 kept the boost limits at 13 W and 19 W or higher, so lower settings had little effect.
- A newer ROG Ally that Scarlett doesn't know yet (any ASUS `RC7x` model) gets performance control with safe
  limits, up to 20 W, until it's added with its full range.
- Armoury Crate plans with slightly different names are found when switching performance modes.
- Scarlett no longer turns off Armoury Crate's power control on a device where it can't set power limits itself.
  The setting explains why it's unavailable: the device isn't a recognized ROG Ally, or ASUS's system driver is missing.

## 0.1.7 (2026-12-04)

- Reduce idle CPU/GPU work by pausing hidden launcher views, loading artwork on demand, deferring library work until it is visible, and checking running games in the background. Home animations retain their original Square and Portrait transitions.
- New installs have gameplay clip recording turned off by default; existing clip settings are preserved.
- Add ROG Xbox Ally X20 detection and firmware-compatible performance limits. The X20 appears in device setup, and existing X20 installs are moved to its profile unless they were set to Living-room PC.
- Set per-game command-line arguments in **Game options → Launch options**. Scarlett saves them across library refreshes.
- **Settings → Home → Minimal UI** hides the source pill and the standalone **Jump back in** heading.
- Quick Resume restores Steam Input during the resume screen after sleep, before unpausing the game. It
  skips the controller reset when Windows has already reconnected the controller with the game in focus.

## 0.1.6 (2026-12-03)

- The launcher is ready for community translations. Its English strings live in a WinUI resource catalog,
  and the contributing guide explains how to add and test a language.
- Home's wide tiles use Steam's 460 × 215 proportions. Steam games keep their headers, and Microsoft Store games
  look for an exact Steam match, then matching SteamGridDB art, then crop the Microsoft Store image as a fallback.
  The update prompt offers to replace only Xbox tile artwork that doesn't fit. Xbox artwork fills the tile and
  can crop at the edges when matching art is unavailable. Artwork you picked is kept.
- The artwork picker uses the correct proportions for wide tiles, square tiles and covers. Applying rectangle
  artwork updates the Home tile right away.
- **Portrait** uses Library covers on Home and opens into wide artwork when selected. **Fixed portrait** grows
  while staying vertical. **Fixed square** grows while staying square.
- **Game logos** in Settings → Home switches between artwork and plain text for game titles on Home.
- **Change artwork** can search by another game name and offers matching Microsoft Store, Steam and SteamGridDB
  images where available. Official store results are available without a SteamGridDB key.
- **Steam Input works in games resumed after sleep.** The Ally's controller disconnects in standby and reconnects on
  wake. A game frozen in Quick Resume missed that, and with Steam Input it then ignored the controller until the
  device slept and woke again with the game open. When such a game is resumed, Scarlett now switches the built-in
  controller off and on once the game is back in front (about a second without input), so Steam Input picks it up
  again.

## 0.1.5 (2026-12-03)

- **Your whole Steam library in Library → All games**, installed or not, with no SteamGridDB key needed:
  - Signed in to Steam in Scarlett, the list comes from your Steam account itself, so every game you own shows up.
    Without the sign-in, Scarlett lists the games Steam keeps on this PC.
  - Names come from Steam's own data on this PC (SteamGridDB is only a last resort), so uninstalled games are no longer
    left out when there's no SteamGridDB key.
  - Only games: software, tools, DLC, soundtracks and videos are left out. Steam software you've installed (such as
    Wallpaper Engine) moves to Library → Apps, so you can still open it.
- **Quick Resume notices games that end while suspended** (for example while the device sleeps) within a few seconds,
  instead of keeping them on Home and waiting on a window that's gone when you resume. Scarlett's log notes how the
  game ended, to help track down why.

## 0.1.4 (2026-12-03)

- **Rename games** from Game options (≡ → Rename, next to Change artwork). Your name stays after library refreshes,
  and Reset to default brings back the store's name. Renaming a store game keeps its artwork, because Scarlett finds
  that art by the store's name or ID. A game you added yourself looks for art under its new name, so renaming
  something like "Setup" to the game's real title can find its art. Art you picked yourself is always kept.
- **Xbox artwork from the Microsoft Store:** Xbox and Game Pass games now use their official store art (cover,
  tile, banner and square tile) by product ID, before looking anything up by name. Lookups by name must now match the
  title exactly. If Scarlett can't find a confident match, it shows a plain tile instead of another game's art. Art
  found the old way is fetched once more after updating (art you picked is kept).
- **Apps get no game art.** Apps you add (Library → Apps) used to get game art found by their name, so an app called
  "Terminal" could show a game's cover. Only games get artwork now, and apps don't offer Change artwork.
- **Installing Microsoft Store bundles works.** Bundles such as *Minecraft: Java & Bedrock Edition for PC* failed straight
  away (error `0x803FB104`): Windows can't install a bundle's own ID. Scarlett now installs the games in it one by one
  (for Minecraft: the Minecraft Launcher, Minecraft for Windows and Minecraft: Java Edition).
- An Xbox install that's stuck waiting because a Windows component it needs failed to download now stops with a
  message saying so, instead of showing "Starting…" forever. Store errors such as "Microsoft's download service isn't
  answering" are explained instead of showing only a code.
- **The loading screen follows updates and tells you when a game needs you**, instead of loading forever:
  - Updates are loading steps with progress: an Xbox game updating before it starts ("Updating Minecraft for Windows…
    42%"), a launcher's updater dialog, and Xbox's own launch screen. Press Y to see the window.
  - A window from the game that isn't the game itself and isn't making progress (an error, or a stub like Minecraft:
    Java Edition's "click here to use the launcher to play") shows a "needs you" card: A shows the window, Y comes back.
  - The loading screen ends with the reason when an update fails, or when the game or Xbox's launch screen closes
    before the game's window appears.
  - Windows that Xbox mode hides because they aren't in front are no longer mistaken for hidden ones.
  - After showing a window with Y, coming back to Scarlett any way (Y, the app switcher, the Xbox button) brings the
    loading screen back with the controller working, instead of leaving Scarlett unresponsive.
- **Hide games and apps** from Game options (≡ → Hide). They leave Home and the Library and wait under Library → Hidden,
  where ≡ → Show in library brings them back.
- **Add a game or app with File Explorer:** Browse for a program opens File Explorer's file picker (programs, shortcuts
  and Steam shortcuts) instead of stepping through folders with the controller.
- **Apps show their own icon** as their art. Games you added yourself that have no art anywhere also use their icon.
- **Trigger actuation** (Settings → Controller → Triggers, per game in a game's map, and in the in-game menu's
  Controller tab): choose how far each trigger is pulled before it counts as fully pressed, from Instant (the lightest
  touch, 5% in so a trigger at rest never counts as pressed) to Full press (the trigger's normal pull). A live meter shows how far you're pulling each
  trigger against a line at the actuation point, with the number games see (100% at the line). Crossing the line
  clicks that trigger's motor and its side of the grip, and the bar flashes green. The meter redraws every display
  frame. Over a game (the in-game menu) Windows only gives Scarlett one combined trigger reading, so the meter there
  shows one trigger at a time; Settings → Controller shows both at once. The controller's own chip applies
  it, so it works in every game. Scarlett asks the chip whether it supports this, so any ROG Ally model whose
  controller firmware does gets the option.
- **Time played and achievements on Home:** the selected game shows how long you've played, achievement progress with a
  bar, and your latest unlock, under its title. Game pages show them too, and Options lists every achievement. Turn
  them off in Settings → Home or during setup.
  - Steam and Epic times come from the launchers themselves (Steam's own records; Epic's, through your Epic sign-in), so
    they match what the launcher shows. Scarlett times the rest: Xbox and other games, and Epic games started through
    Legendary, which Epic doesn't see. Time a launcher already counts is never added twice.
  - Achievements come from Steam (what Steam keeps on this PC) and Epic (Epic's achievement service, through your Epic
    sign-in). Hidden ones stay hidden until you unlock them.
- **Smoother sliders** in Settings, the in-game menu and Command Center: values glide to where they're going and keep
  up with a held button, holding left or right speeds up after a second, and pushing past either end knocks against
  it (with a light rumble in Scarlett). The in-game menu shows each change straight away instead of after Command
  Center reports back.
- Command Center: the brightness and volume bars can be selected with the controller (moving down from the quick
  settings no longer skips them), moved with left / right, and tapped or dragged; − and + still step them.
- Command Center: choosing something in an options sheet (≡ on a tile) keeps the controller in the sheet instead of
  jumping to the tiles behind it. Only B (or Done) leaves the sheet, back to the tile you opened it from.
- Xbox games whose install data names them with a resource reference (`ms-resource:`) now show the name Windows uses.
- **Steam shortcuts in Add game:** Steam's desktop shortcuts (and Steam shortcuts in the Start menu) are listed first
  under Add a game. They start through Steam, so your Steam Input setup carries over. Shortcuts to Steam games that
  are already installed show as already in your library.
- **Search works the same on the Library, Game Pass and the Store**, with one cursor:
  - Moving up from the top row puts the cursor on the search bar. A starts typing and brings up the keyboard; Down
    or B goes back to the game you were on. Y does both at once: it jumps to the search bar and starts typing.
  - The touch keyboard now actually comes up when you start a search.
  - Leaving the Library's search no longer leaves the controller stuck in the search bar.
  - The Store's search bar can now be reached by moving up, not only with Y.
- **Library: X opens Sort and filter.** Sort by Recently played, A–Z or the new **Most played** (by time played), and
  filter by store, from one panel. (Y used to switch the sort; it's search now.)
- **Game Pass: X opens All games** (it was Y, which is search now).

### Known issues
- In the in-game menu, the trigger meter can't show both triggers pressed at once: with a game in front, Windows only
  gives Scarlett one combined trigger reading (XInput and GameInput don't reach it there), so pressing both reads as
  neither. Each trigger alone is accurate, and Settings → Controller shows both together.
- Time played for Xbox games starts with this version: Scarlett times them itself, so earlier play isn't counted.
- Epic achievements come from the store API the Epic Games Launcher uses, which isn't documented and may change.

### Coming later
- Xbox achievements and time played, through an Xbox sign-in (waiting on Microsoft's approval for Xbox services).

## 0.1.3 (2026-12-02)

- **No more Developer Mode step.** Setup turns Developer Mode on just while Scarlett installs and puts it back
  straight after, so installing works on PCs where it's off. Windows asks for approval once.
- Setup checks for Windows 11 build 26100.7019 or later by its full build number, and explains error `0x80073CFD`
  (Windows too old) instead of a generic failure.
- New **Friends** page next to Game Pass and Store (turn it off in Settings → Home or during setup). It lists your
  Steam and Epic friends with their pictures, grouped into playing, online and offline, and shows the selected
  friend's current or last game as square art, ready to play or open. LT/RT filters by service. With Steam linked,
  Scarlett reads your friends' recently played games the way Steam shows them to you as a friend. Epic only shares
  when friends were last online. Xbox friends are coming soon. Friends is no longer in the System menu.
- **Update messages:** Scarlett tells you when a new version is out (a message, and a dot on the Settings icon) and
  checks while it stays open. Updates have their own section in Settings, with an option to install updates
  automatically when you're on Home with no game running. Setup asks whether to install updates automatically, just
  tell you, or do neither.
- Change the name shown at the top of Home in Settings → Accounts → Your name.
- **Square** is now the default Home theme for new setups, and the first option in setup.
- Game Pass: removed the "Installed from Game Pass" row and the installed count, which missed games installed outside
  the Xbox app's usual folders.

## 0.1.2 (2026-12-02)

- New Home theme, **Square**: games in the row show square tiles, and the selected game opens into its wide art as
  it grows. Square art comes from SteamGridDB when you've added a key (or pick your own under Change artwork →
  Square tile); otherwise Scarlett builds a tile from the game's background art and logo. Choose it during setup or
  in Settings → Home → Theme.
- The **Wide** theme (the default in this version) keeps every tile in its art's 16:9 shape: the selected game just grows,
  instead of switching from a cropped square to a wide card.
- Home settings are split in two: **Theme** (how tiles look) and Quick Resume **Position** (Row, Strip or Panel,
  formerly "Layout"). Setup asks for each separately.
- Button legends (A, B, LB, RB and the rest) are centered vertically in their outlines throughout Scarlett and the
  in-game menu.

## 0.1.1 (2026-12-02)

- In-game menu: the controller works again while the menu is over a game. Windows doesn't always pass controller
  input to apps in the background, and the menu leaves the game in front; Scarlett now reads the controller directly
  (left stick, d-pad, buttons and triggers), the same way it already read the Command Center button.
- Quick Resume: a game that closes while suspended (Windows or the game ended it) leaves Quick Resume within a few
  seconds, instead of staying there until Scarlett restarted.
- If another app switches Armoury Crate back on while Scarlett controls performance (uninstalling another handheld
  tool can do this), Scarlett notices when it comes to the front and offers to switch Armoury Crate off again or hand
  performance back to it. Before, both ran at once: they fought over power limits and the Command Center button
  could open Armoury Crate.
- Switching performance control to Scarlett no longer fails when Armoury Crate's service is slow to stop (for
  example right after switching to Armoury Crate and back).

## 0.1.0 (2026-12-02)

First public preview. Tested on the ROG Xbox Ally X.

### First run
- First-run setup recognizes your ROG Ally model and walks through device control, Quick Resume, the Home layout,
  optional pages, SteamGridDB artwork and accounts.
- A guided tour of the launcher: it highlights each part of the screen and asks you to press the button that uses
  it. On a recognized Ally, an arrow at the edge of the screen points to the Menu, View and Command Center buttons.
  Hold B to skip; Settings → About → Take the tour starts it again.
- Steam sign-in inside Scarlett. Epic: use the Epic Games Launcher's sign-in (recommended), Epic's own sign-in page
  inside Scarlett, or a code from your browser for Google and Apple sign-in.
- Pictures of your Ally in setup and Controller settings are ASUS's product images, downloaded on your device the
  first time they're needed (not included in Scarlett).

### Library
- Steam, Epic Games Store, Xbox / Microsoft Store and Game Pass games in one library, plus games and apps you add yourself.
- Install and uninstall Steam, Epic (through Legendary) and Xbox games from Scarlett.
- Cover art from each store, with optional SteamGridDB artwork and per-game art overrides; without a SteamGridDB key,
  exact Steam title matches still get art.

### Home
- Your last game up front with a "Jump back in" row.
- Quick Resume: suspend several games and resume where you left off, with an optional short clip of each.
- Layout, background and clock options. The default Row layout puts suspended games first in the row, in their own
  Quick Resume group.

### Store and Game Pass
- Browse Game Pass and the stores in one place, with prices compared across stores (CheapShark, optional IsThereAnyDeal key).

### In game
- Performance overlay in four styles (minimal, row, compact, full), each showing the items you choose
  (Settings → Overlay, or Menu on the Overlay tile).
- Full-screen in-game menu on the Command Center button, which can pause the game while it's open.
- FPS counter.

### ROG Xbox Ally
- Power limits per game, or Armoury Crate's performance modes. Only enabled on recognized Ally models
  (ROG Ally, Ally X, Xbox Ally, Xbox Ally X), each with its own maximum.
- Scarlett Command Center, a Game Bar widget: a power limit slider with a dot for each
  mode (A, then left / right adjusts it 1 W at a time and switches to Manual; the Manual dot follows your last Manual
  watts for the open game), a button per mode with LT / RT to step between them, and quick-setting tiles where A steps to the next value (resolution 720p ↔ 1080p and
  higher on an external display, refresh rate, overlay style, FSR, frame generation) and Menu opens the tile's options.
- AMD graphics: FSR (Radeon Super Resolution) with sharpness, frame generation (AMD Fluid Motion Frames) and
  Radeon Image Sharpening, from the Command Center or Settings → Graphics.
- Controller remapping, including the back buttons, with a picture of your model showing which button you're changing.
- Scarlett device control can lower the power limit while games are suspended and Scarlett is in front.

### Setup and updates
- One-file installer (`ScarlettSetup-0.1.0-x64.exe`): checks your PC, trusts the signing certificate and installs
  the framework packages, Scarlett and the widget. Developer Mode isn't needed. "Open Scarlett" keeps setup on
  screen until Scarlett has started.
- A setup screen explains what's missing when Xbox mode can't start (unsupported Windows, limited edition,
  Scarlett not chosen as the home app).
- In-app updates: Settings → About → Updates downloads and verifies the latest GitHub installer and runs it
  to update Scarlett and Command Center in place.

### Privacy and diagnostics
- API keys (SteamGridDB, IsThereAnyDeal) are kept in the Windows Credential Locker, not in the settings file.
- A trace log (`LaunchTrace.log`, capped at about 2 MB) for bug reports: Settings → About → Open log folder.

Scarlett started as a fork of [OmniConsole](https://github.com/8bit2qubit/OmniConsole) by 8bit2qubit and has since been rewritten.
