<p align="center">
  <img src="Scarlett/Assets/Square150x150Logo.scale-200.png" alt="Scarlett" width="96">
</p>

<h1 align="center">Scarlett</h1>

<p align="center">
  <a href="https://discord.gg/aXgXAAMtWu"><img src="https://img.shields.io/badge/Discord-Join%20the%20server-5865F2?style=for-the-badge&logo=discord&logoColor=white" alt="Join the Scarlett Discord server"></a>
</p>

<p align="center">
  A console-style launcher for Windows handhelds and living-room PCs.<br>
  Built for the ROG Ally family, with experimental Lenovo Legion Go support. Free and open source (MIT).
</p>

<p align="center">
  <a href="https://eltarras.github.io/scarlett/">Website</a> ·
  <a href="https://github.com/Eltarras/scarlett/releases/latest">Download</a>
</p>

---

Scarlett is a controller-first launcher for Windows 11. Use it as your **Xbox mode** home app or run it
full-screen on a living-room PC.
Install games from multiple stores in one place, and switch between games without starting them over.
[Visit the Scarlett website for ROG Ally setup and compatibility](https://eltarras.github.io/scarlett/).

> Scarlett is in early preview and has been tested on the ROG Xbox Ally X. Support for the Lenovo Legion Go,
> Legion Go 2 and Legion Go S is experimental and not yet confirmed on a device.
> See the [changelog](CHANGELOG.md) for released and upcoming changes.

## Features

- **Library.** Browse installed games from Steam, Epic Games Store, Xbox / Microsoft Store (including Game Pass),
  and GOG. Add other games and apps manually, or uninstall games from any of the four stores.
- **Launch options.** Open a title's **Game options → Launch options** to enter extra arguments for Steam games,
  Windows executables and shortcuts, Xbox / Microsoft Store apps, or Epic games launched through Legendary.
  For example, add `Battle.net.exe` to the library and enter `--exec="launch WoWF"` for World of Warcraft Forever.
- **Built-in download manager.** Queue and install games from Steam, Epic Games Store and Xbox / Microsoft Store
  (including Game Pass) without bouncing between launchers. Track progress and reorder installs in **Library → Downloads**.
  Scarlett uses [Legendary](https://github.com/legendary-gl/legendary) for Epic games.
- **Game artwork.** Use store covers, banners and logos, choose per-game artwork, or add community artwork
  with an optional [SteamGridDB](https://www.steamgriddb.com) API key.
- **Quick Resume.** Switch between supported games and pick up where you left off without relaunching.
  Scarlett freezes the game and trims its working set, so Windows can move memory pages to its disk-backed page file
  and reclaim RAM for the game you're playing next. The game process stays alive, so Quick Resume cannot restore it after a restart.
  You can also suspend games automatically when switching and show short gameplay clips on their Home cards.
  **Enhanced Sleep** can suspend the active game as the display turns off and return to it after wake and unlock.
  See the [ROG Xbox Ally X test procedure](docs/enhanced-sleep-testing.md) for hardware checks and limits.
  Home offers a choice of background, clock format and where suspended games appear. **Minimal UI** hides the
  source pill and shows the **Jump back in** heading only when it separates games in the same row as Quick Resume.
- **Friends.** See your Steam, Epic and Xbox friends in one list: who's playing what, who's online, and the
  last game each friend played, with that game ready to play or open. Steam needs the account linked in Scarlett;
  Xbox friends are coming soon.
- **Store and Game Pass.** Browse the Game Pass catalog and compare PC game deals across stores. An optional
  [IsThereAnyDeal](https://isthereanydeal.com) API key enables local-currency prices for more offers.
- **In-game menu.** Use the Ally's Command Center button to open Scarlett's full-screen menu to resume,
  suspend or close a game and adjust performance, display and controller settings. The menu can pause the
  current game while it is open. The performance overlay offers four layouts and an FPS counter.
- **Ally controls.** Use Armoury Crate's performance modes or let Scarlett set separate per-game power limits
  for battery and plugged-in play. Remap controller inputs, including the back buttons. The **Scarlett
  Command Center** Game Bar widget offers power modes and quick controls for display resolution, refresh rate,
  the performance overlay, AMD Radeon Super Resolution and AMD Fluid Motion Frames.

## Scarlett on the ROG Xbox Ally

[![Scarlett Home with Quick Resume and Jump back in](docs/screenshots/home-demoplayer.webp)](https://eltarras.github.io/scarlett/)

[See Scarlett Home on the ROG Xbox Ally and Xbox Ally X](https://eltarras.github.io/scarlett/).

## Requirements

- **Windows 11** build 26100.7019 or later, with an Xbox-compatible controller or built-in controls.
- To use Scarlett as the Xbox mode home app, enable **Choose home app** in Windows Settings → Gaming → Xbox mode.
  The ROG Xbox Ally and ROG Xbox Ally X ship with this option. See [Microsoft's Xbox mode guide](https://support.microsoft.com/en-us/servicing/os/windows/docs/2025/10/windows-gaming-full-screen-experience).
  On a PC with standard Xbox mode, you can enable the handheld experience with the
  [Xbox Full Screen Experience Tool](https://github.com/8bit2qubit/XboxFullScreenExperienceTool).

> [!NOTE]
> **Developer Mode is only a manual setup step on older installers.** Builds newer than **0.1.3** install
> without Developer Mode. In **0.1.3**, setup handles it automatically: it turns Developer Mode on during
> installation and restores your previous setting afterward. If you’re installing a version **older than 0.1.3**,
> you may need to enable Developer Mode yourself.

See [Supported devices](#supported-devices) for what Scarlett does on each handheld.

## Supported devices

Scarlett runs as a launcher on any PC that meets the requirements above. Device-specific features depend on
the model.

### Full support

**ROG Ally**, **ROG Ally X**, **ROG Xbox Ally** and **ROG Xbox Ally X**: power modes and per-game power limits,
the Command Center and Library buttons, controller remapping, and the device's own picture in setup and
Controller settings. These are the devices Scarlett is developed and tested on.

### Experimental support

**Lenovo Legion Go** (83E1), **Legion Go 2** (83N0, 83N1) and **Legion Go S** (83L3, 83N6, 83Q2, 83Q3).

> [!WARNING]
> Legion Go support was written without a Legion Go. It follows the firmware interface that open-source tools
> already use on these devices, and **none of it has been confirmed on real hardware yet**. Legion Space stays
> in charge unless you choose Scarlett control, and you can switch back at any time in
> **Settings → Performance**. If you own one, [your test results are wanted](CONTRIBUTING.md#lenovo-legion-go-owners-what-we-need):
> reply on the [call for Legion Go testers](https://github.com/Eltarras/scarlett/issues/11).

What is there, untested:

- **Recognition.** Setup names the model and marks it experimental. All three models are also in setup's
  device list and under **Settings → Device**, so you can pick yours if it isn't recognized. Picking a model
  only changes what Scarlett shows: power limits and the Legion buttons need the device to be recognized.
- **Per-game power limits**, with separate limits on battery and plugged in, from 7 W up to 30 W (Legion Go,
  Legion Go S) or 35 W (Legion Go 2). This needs Scarlett control, which stops Legion Space's background
  service and apps and asks for administrator approval when you switch.
- **Legion L and Legion R**, while Scarlett is in control: Legion L opens the Library, Legion R opens the
  in-game menu.
- **A drawing of the device**, front and top, in setup and Controller settings.

What is missing:

- **Controller remapping.** Scarlett can't change what the buttons send on a Legion Go, including the back
  and side buttons (Y1 to Y3, M1 to M3). Set them up in Legion Space before switching to Scarlett control.
  Settings → Controller only offers a keyboard key per button.
- **Controller features**: gyro, FPS mode, the touchpad, vibration strength, stick dead zones and lighting.
- **Detached controllers** on the Legion Go and Legion Go 2. Nothing is known yet about how Legion L and
  Legion R behave when the controllers are off the tablet.
- **Lenovo's thermal modes and fan control.** Quiet, Balanced and Performance in Scarlett are watt presets
  (8, 15 and 25 W), not Lenovo's own modes, and there is no fan curve or fan speed setting.
- **The Legion Go S's higher limits.** It is capped at 30 W until its real ceiling is confirmed.
- **Charge limit**, and fan speed and temperature readings.
- **The Command Center widget in Game Bar** still shows the Ally's mode names and may show empty readings.
- **Tour pointers.** The welcome tour doesn't point at where the buttons are on the device.
- **While Legion Space is in charge**, Scarlett leaves Legion L and Legion R to it and sets no power limits.

### Other devices

Every other Windows handheld, including MSI Claw and ONEXPLAYER models, uses the generic **Another handheld**
setup: Scarlett works as a launcher with standard gamepad input, and power and extra buttons stay with the
device's own software. Their own setups are planned for a future update.

## Install

1. Download **`ScarlettSetup-<version>-x64.exe`** from the [latest release](https://github.com/Eltarras/scarlett/releases/latest).
2. Run the installer and choose **Install**. Setup installs Scarlett, the Scarlett Command Center widget
   and any missing runtime dependencies. Windows may ask for administrator approval to trust Scarlett's
   package signing certificate. If SmartScreen shows **Windows protected your PC**, choose **More info → Run anyway**.
3. Open Scarlett and choose your device during setup. For a TV setup, choose **Living-room PC**.
4. To use Scarlett as your Xbox mode home app, select **Scarlett** in Windows Settings → **Gaming → Xbox mode → Choose home app**.
5. To keep the widget handy, open Game Bar and pin **Scarlett Command Center** from the widget menu.

### Living-room PC

- Choose **Living-room PC** in setup or under **Settings → Device → Device profile**. If Scarlett opens its Xbox mode setup screen, choose **Use as living-room PC**. Scarlett then opens directly in full screen when started from the Windows desktop.
- Enable **Settings → System → Start Scarlett at sign-in** to open Scarlett automatically.
- Press **View + Menu** together to open the in-game menu for a recognized game or get back to Home from an external window. On a keyboard, use **Ctrl + Shift + M** for the same shortcut and **Ctrl + Shift + H** to go straight to Home.
- **Settings → In game → Menu button** switches that to a tap of the **Xbox button** instead. Holding the Xbox button is left to Windows.
- While Scarlett is running it turns off the Windows shortcut on the menu button you chose, both under **Windows Settings → Gaming → Game Bar**: *Use View + Menu as Guide button in apps*, or *Allow your controller to open Game Bar* (**Win + G** still opens it). Scarlett puts the Windows setting back when it closes or when you change the menu button.
- Scarlett sizes its screens to fit your display, including ultrawide monitors, whatever the resolution or Windows scaling. **Settings → System → Interface size** makes everything larger or smaller.
- Open **System → Quick Settings** to choose audio output and the launcher display, connect to Wi-Fi, or pair a Bluetooth device. Windows may ask for location permission or pairing confirmation.
- The in-game **Display** tab changes the resolution or refresh rate on the display where the game is running. Unconfirmed changes revert after 15 seconds.
- Windows manages the PC’s power settings. The in-game **Performance** tab provides the performance overlay controls.
- **System → Running games** lets you return to a game, ask it to close, or confirm a force close. **Settings → Accounts → Store setup** links to store sign-in and missing Xbox components. Supported checkout links can be scanned with a phone.

| Action | Keyboard |
|---|---|
| D-pad | Arrow keys |
| A / B | Enter or Space / Esc |
| X / Y | X / Y |
| LB / RB | Q / E |
| LT / RT | Page Up / Page Down |
| Menu / View | M / V |

On first launch, setup walks through device selection, power control, Quick Resume, the Home theme and
layout, optional pages, automatic updates, artwork and account sign-in. Then a short guided tour shows you around the launcher (hold B to skip it). Installed games appear automatically. Linking Steam adds public profile activity, signing in
to Epic adds your owned games, and Xbox uses the account signed in to the Xbox app.

### Update

Scarlett tells you when a new version is out (a message, and a dot on the Settings icon). Open **Settings → Updates**
and choose **Check for updates** to download and install it. To have Scarlett install new versions on its own, turn on
**Install updates automatically** there: it updates when you're back on Home with no game running.
Scarlett verifies the installer from GitHub and opens setup to update the app and widget in place.
You can also run the installer from a newer release directly.

## Build from source

Use Windows 11 and the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0). Enable Windows
Developer Mode to register the app and widget from their unpackaged build layouts. To build the widget,
install Visual Studio with the **Universal Windows Platform** workload.

```powershell
git clone https://github.com/Eltarras/scarlett.git C:\dev\scarlett-launcher
cd C:\dev\scarlett-launcher

dotnet build Scarlett\Scarlett.csproj -c Debug -p:Platform=x64
powershell -ExecutionPolicy Bypass -File scripts\deploy.ps1
```

If you clone to another location, update the source path in [scripts/deploy.ps1](scripts/deploy.ps1).

To deploy the widget, open `ScarlettWidget\ScarlettWidget.csproj` in Visual Studio and create a
sideloading package for x64 with **Publish → Create App Packages**. Then run
`powershell -ExecutionPolicy Bypass -File scripts\deploy-widget.ps1`.

For remote development, configure an SSH host named `ally` or set `ALLY_HOST`. Run
`scripts/ally.sh all` to sync, build, deploy and launch Scarlett on the handheld. Use
`scripts/ally.sh log` for logs and `scripts/ally.sh shot` for a screenshot.

### Making a release

1. Set the same version in `Scarlett\Package.appxmanifest` and `ScarlettWidget\Package.appxmanifest` (for example
   `0.2.0.0`), and add a `## 0.2.0 (date)` section to `CHANGELOG.md`.
2. Push an annotated tag: `git tag -a v0.2.0 -m "Scarlett 0.2.0" && git push origin v0.2.0`. The
   [Release workflow](.github/workflows/release.yml) builds and signs `ScarlettSetup-<version>-x64.exe` on GitHub,
   then publishes the release as the latest, with that changelog section as its notes. Scarlett uses the tag,
   installer filename and SHA-256 digest reported by GitHub to deliver updates.
3. Every release must be signed with the same `CN=ScarlettDev` certificate so Windows can upgrade existing
   installations in place. The workflow reads it from the `SIGNING_PFX_BASE64` and `SIGNING_PFX_PASSWORD`
   repository secrets. Never commit the `.pfx`.

To build an installer locally instead, run `powershell -ExecutionPolicy Bypass -File scripts\package.ps1` on Windows.
It signs with the `CN=ScarlettDev` certificate from your user certificate store (and creates one on first run, so
import the release certificate first if you have it).

## Troubleshooting

- If an installer **older than 0.1.3** fails at the **Scarlett** step with "invalid catalog" or `0x80073CF6`,
  download the [latest release](https://github.com/Eltarras/scarlett/releases/latest). If you need the older
  installer, turn on Developer Mode (Settings → System → For developers) and run setup again.
- Use **Settings → About → Recent log** to read or copy the latest log entries. **Settings → Updates → Repair Scarlett** downloads the latest verified installer when a compatible release is available.
- To switch back to the Xbox home screen, go to **Gaming → Xbox mode → Choose home app** in Windows Settings
  and select **Xbox**.
- To leave Xbox mode, go to **Settings → System → Switch to desktop mode** in Scarlett.

Found a bug? Please open an issue with the steps to reproduce it and your log.
For questions and help with setup, ask on the [Scarlett Discord](https://discord.gg/aXgXAAMtWu).

## Contributing

Issues and pull requests are welcome. Scarlett is a hobby project with a single maintainer, so please
open an issue to discuss larger changes before starting on them. For quick questions, join the
[Scarlett Discord](https://discord.gg/aXgXAAMtWu).

**Own a handheld other than a ROG Ally?** Scarlett needs people to add setup and onboarding for their devices.
See [CONTRIBUTING.md](CONTRIBUTING.md) for what that involves and other ways to help.

## License and credits

Scarlett is released under the [MIT License](LICENSE). See [third-party notices](THIRD-PARTY-NOTICES.md)
for the licenses of bundled and downloaded components.

Scarlett started as a fork of [OmniConsole](https://github.com/8bit2qubit/OmniConsole) by 8bit2qubit and has
since been rewritten. Thanks to 8bit2qubit for OmniConsole and the Xbox Full Screen Experience Tool.

Scarlett is an independent project. Xbox, Windows and Game Bar are trademarks of Microsoft. ROG and
Armoury Crate are trademarks of ASUSTeK.
