# MSI Claw 8 EX AI+ (CG3EM) — experimental port

Base: upstream Scarlett 0.3.0 (f1f5d238). This branch is not a hardware-validated release.

## What's implemented

- Exact MSI CG3EM / MS-1T91 detection and experimental setup option.
- PL1 8–35 W, PL2 10–45 W, minimum PL1 + 2 W. Scarlett's 10/15/20/25/30/35 W limits and game presets use the MSI_ACPI backend.
- Two-fan automatic / high cooling control, retaining firmware ceiling and never lowering duties.
- 60/80/100% charge limits; CPU temperature read-back.
- Stick and ABXY lighting: static, breathing, cycle and rainbow via the vendor HID configuration slice. Changes are RAM-only and verified by rereading the lighting block.
- Standard Scarlett launcher, game library and normal XInput navigation. No override of the MSI controller, BIOS or drivers.

## How to test the experimental branch

1. Build via upstream's Windows package script with Visual Studio UWP + C++ workloads and .NET 9, or use a successful build artifact if one is provided. A local/fork certificate is not upstream's. Back up your Scarlett settings before installing; don't remove the existing package unless required by the install.
2. Keep MSI Center M available for rollback. Set it to Manual at a known manufacturer-supported limit (e.g. 17 W / 19 W).
3. Close any ClawConfigurator, ClawTweaks, Handheld Companion or other program writing the same hardware. Scarlett now stops known MSI Center M supervising tasks, the verified Foundation service, launcher, server and widget processes when you approve the handoff. It leaves all task registrations and service startup settings intact so normal startup can recover after a forced stop or reboot.
4. In Scarlett choose Scarlett performance control and approve the session helper UAC prompt. If the probe fails, no power command will run. If the app restarts, choose control again to restart the helper.
5. Test 10 W and 15 W under load first, confirm readings in an independent tool, then test charge and fan auto/high. Check read-back and sleep/wake. A logged request is not proof of a hardware result.
6. Give control back to MSI Center M or close Scarlett; the helper restarts the tasks and Foundation service that were running before selection. Verify factory behavior. The helper tries to restore captured power and auto cooling at handoff or normal parent exit; on forced termination/reboot, use MSI Center M to verify/reset.

The firmware helper accepts only fixed validated operations over a per-session local pipe. It uses native MSI_ACPI WMI (Get/Set_SlaveBattery; Get/Set_AP; Get/Set_Fan; Get_Temperature). Device identity and competing programs are checked; no raw registers, firmware flashing, persistent privileged service or broad BIOS writes.

## Still requires actual device work

No real Windows/Claw hardware is attached to this development environment. The first Claw implementation deliberately does not claim full support: one observed front-button event is now implemented (see 0.3.0.5 below), but no second-front-button or M1/M2 remapping, no gyro/IMU, haptic strength, Intel IGCL tuning, separate per-fan curves, GPU temperature/fan RPM decoding or Claw-specific Enhanced Sleep controller restart. Controller mode stays at the hardware-selected mode unless the player explicitly changes it in Scarlett. Upstream Quick Resume and ordinary Windows sleep are separate from those experimental device-specific capabilities.

Protocol facts: https://github.com/Stev3FrencH/ClawConfigurator/blob/fdb2e3acfbafe94a584425f1185a616d0e329c42/docs/hardware-notes.md . Tested source model in that project is CG3EM/MS-1T91, BIOS E1T91IMS.10A. Recheck after updates. The Scarlett integration itself needs tests on the real device.

## Migration from 0.3.0.3

The former external Claw Tweaks installer/open integration has been removed. If you used it previously, restore/uninstall that app through its own uninstaller and restart Windows. Scarlett will refuse to compete with a detected third-party device controller.

Build version: 0.3.0.23 (fork experimental). Install this build once from the fork's release page, then choose Experimental under Settings → Updates and about. Both channels check Rage212/scarlett- (Stable only offers non-prereleases; none are planned yet). The original 0.3.0.1 updater checks upstream and cannot see this release. Each experimental installer may need one Windows approval for its signing certificate if a persistent fork signing certificate has not been set up.

## Enhanced Sleep (0.3.0.4)

Experimental power button support for detected CG3EM/MS-1T91 only. Toggle Settings → Sleep → Enhanced sleep off and on, approve the existing trace setup if requested, and sign out/in if prompted. Put the device to sleep and wake it with the physical button. Wait two seconds after waking, then press again within 30 seconds. A real readable button event confirms trace ownership; otherwise the daemon restores Windows' previous power button action. The button source is stored separately from Ally/Legion. The Windows trace permissions, existing daemon watchdog and plan restore guard remain in use. Scarlett's own Sleep action is available independently. Dark-screen download mode is intentionally disabled on Claw, and controller restart is still unsupported. This has not been verified on physical Claw hardware.

## Native feature parity — 0.3.0.5

Claw Tweaks is no longer installed, launched, or called by Scarlett. Its presence is checked solely to prevent competing hardware writers. If it was installed by an older build, restore/uninstall it with its own uninstaller and reboot before choosing Scarlett in Performance control. MSI Center M can be restored by giving control back.

- Native front-button routing: the elevated session subscribes to MSI_Event and relays the publicly documented 0x220029 event. Settings → Performance → MSI Claw device controls offers single/double press actions. The other front button and rear M1/M2 are **not** claimed; unidentified codes are ignored. No other app or input driver required for the known event.
- Native controller mode: query and change XInput or desktop mode over the exact vendor HID interface, confirm by rereading. Switch back with touch or the hardware mode control. No virtual controller and no automatic sleep cycling.
- Native custom fan curve: one seven-point profile applied to both fans, fixed measured temperature breakpoints, conservative measured factory minimums and monotone duty, firmware ceiling preserved; write or read-back failure attempts to return to automatic control. The lowest point represents the below-47°C band (plotted at 40°C). Fan curve is a global setting for now.
- Existing Scarlett global/per-game power settings, presets, frame limiter, launcher/library, overlay, TDP boost limits, charge limitation and lighting remain native. Control settings are subject to hardware/driver support and existing app restrictions.
- Still outstanding: native independent front/back button remapping and macros, controller deadzones/rumble/gyro and virtual controller, per-game fan/RGB/controller profiles, Intel IGCL frame generation/colour/sharpness/scaling/driver FPS limiter, extended sensor telemetry, battery calibration and optional CyanNova library-specific functionality. No feature is claimed complete merely because a UI exists.

Protocol evidence: public ClawConfigurator hardware notes at commit fdb2e3acfbafe94a584425f1185a616d0e329c42 (MIT). Claw Tweaks feature inventory from its public README; its AGPL code, UI assets and binaries are not reused. The source is original Scarlett implementation and must be checked on a real CG3EM before use beyond experimental testing.

## Native Intel graphics — 0.3.0.6

This build uses Intel's installed Control Library (IGCL) directly; it does not copy Intel driver binaries or use Claw Tweaks. Only the detected CG3EM model and one identifiable integrated Intel adapter are selected. The graphics settings and supported enum choices are queried from the driver with readback after writes. No runtime injection or game modification is performed.

- Settings → Performance → Intel graphics: read the driver, then choose XeSS frame generation multiplier (Application default / 2× / 3× / 4×) and low latency (Off / On / On + boost), only if supported.
- Open the Scarlett game menu beside a running library game. Its XeSS FG Override tile shows an executable-specific picker; the actual game window is used, never a shortcut path. On Home it sets the global profile. Unknown game process identity fails closed. Changing a game-specific override explicitly opts into Intel per-app settings for that executable, which also affects the scope of other Intel settings; "Use global profile (all Intel settings)" restores inheritance.
- This is an Intel driver override, not universal frame generation. Enable native XeSS FG in a compatible game. Some games need a restart and the driver may not expose all multipliers. A confirmed setting is not proof of actual rendered/interpolated FPS. Test the feature on the real Claw before relying on it.
- The Intel frame limiter, display color/sharpness, gyro, hardware back-button macros and independent per-game controller profiles still require implementation or device validation.

API reference: https://github.com/intel/drivers.gpu.control-library/blob/master/include/igcl_api.h and https://github.com/intel/drivers.gpu.control-library/blob/master/Samples/3D_Feature_Samples/3D_Feature_Sample_App.cpp .

## Takeover recovery — 0.3.0.7

A real CG3EM report showed the native helper reaching its WMI probe but reading 0/12 W in user-scenario mode (C6). The previous version interpreted this as an unsupported initial state and the progress window incorrectly blamed UAC.
The helper retries the read twice after stopping the MSI supervisor. A valid firmware pair is saved normally. For the exact observed 0/12 W, C6 case only, it reads the documented MSI Center M AC/DC manual power values for the current power source, without changing the registry. If those have a valid 8–35 W PL1 and PL2 >= PL1+2 (max 45), they become a recovery pair. If not, recovery is the documented automatic Endurance mode (2), not a replay of 0 W or a guessed manual pair. The reason for the zero read is not established. No firmware writes occur during the probe; subsequent writes still use the validated range and must read back. An unsuccessful write attempts recovery. Returning to MSI restarts the known supervisor as before. The fallback can change the original mode when there was no restorable power pair; an exact restoration of an invalid snapshot is not promised.
The control switch now reports the actual Claw helper failure. CI tests the pure recovery selection and mocks the restore operations; it does not execute firmware commands. The user must validate successful takeover and requested power readback on the physical Claw.

## MSI launcher/button takeover — 0.3.0.8

On the physical Claw, Scarlett could show itself as the power controller while the MSI front buttons still opened Center M. Version 0.3.0.7 only stopped the server task and server processes. This version also stops the verified MSI Foundation Service (MSIAPService.exe under the MSI Center M install directory), the exact Server and Updater tasks, launcher, OEM UI and known OSD/Quick Settings processes with verified MSI executable paths. While selected, the elevated session checks approximately every 600 ms and suppresses those components if they relaunch. It fails out if a known launcher or hardware server cannot be stopped; no hardware writes occur while a competing server/service is detected. It restores the tasks/service running at handoff on orderly exit or handback; unchanged startup configuration allows recovery after reboot if the helper is forcibly killed. MSI packages remain registered, so direct Windows activation can still briefly display an OEM app/widget before it is suppressed. Do not remove MSI Center M for this test.

The native firmware listener logs the raw observed event code(s) and displays **Last MSI firmware event** in the Claw performance settings. Test the physical buttons individually, waiting between them; only the previously observed 0x220029 code is routed to Scarlett. A second physical button may use a different firmware event or another input path. No unknown event is automatically mapped. CI validates process identity and uses mock service/task/process functions only; neither button routing nor OEM shutdown has been verified on actual hardware.

## Independent front-button assignments — 0.3.0.9

The owner confirmed that the 0.3.0.8 takeover worked and the MSI Center button opened Scarlett, but wanted the separate Xbox Game Bar / Quick Settings button mapped too. The latter's independent MSI_Event click notification is event identifier 0x58 (low byte of MSIEvt), documented by Handheld Companion's MSI Claw input watcher and inherited by its CG3EM device definition. See the protocol references at https://github.com/Valkirie/HandheldCompanion/blob/655b597ef32f5ba81f645eeea350596ca7bc3697/HandheldCompanion/Devices/MSI/ClawA1M/ClawA1M.Input.cs and https://github.com/Valkirie/HandheldCompanion/blob/655b597ef32f5ba81f645eeea350596ca7bc3697/HandheldCompanion/Devices/MSI/ClawCG3EM/ClawCG3EM.cs . Only the protocol identifier is used; no external controller software, binaries or code are included. The owner-confirmed full MSI Center event 0x220029 remains unchanged. Other notifications are diagnostic only. The EX second-button event still needs confirmation on the physical device.

Settings → Performance → MSI Claw device controls now has separate Single press and Double press rows under each physical button. The MSI Center button retains previous choices; the Quick Settings button defaults to Scarlett Quick access. Each slot can open Scarlett's menu, Quick access, the Scarlett widget, the library, actual Windows Game Bar, Task View, touch keyboard, screenshot, record last moments, Task Manager, desktop controls, nothing, or a custom keyboard key / modified key combination. Explicit Game Bar and Quick access mappings are separate choices on Claw regardless of the generic global Game Bar replacement setting. Assignments are global, saved separately; not per-game, not arbitrary controller input injection, and not hold mappings (WMI gives click notifications only). Double press is independent per button, and if set to Nothing there is no added double-click wait. The Last MSI firmware event row and Recent log provide button diagnostics. The Windows global Xbox Guide shortcut is not changed; if the device independently sends a native Guide or Win+G, it may still need separate device-specific input handling. No fabricated long-press or hardware remap is claimed.

## 0.3.0.10 — Claw EX startup recovery

The owner reported a second mode 6 startup reading, 35/12 W, preventing the front-button listener from starting. Only this exact additional C6 reading follows the existing 0/12 recovery path after the retries. Both readings remain invalid for writes. After a power change, the helper restores validated MSI manual limits for the starting power source or selects automatic Endurance mode if unavailable. The latter can change the original mode. No power write is required to probe. Hardware confirmation remains necessary.

## 0.3.0.23

Up from the top of a tab or its search bar reaches the combined Liquid Glass status button. A opens quick settings. Up and Down choose a row, A selects, B dismisses. Down or B from the header returns to content.

## 0.3.0.22

The 56-pixel Liquid Glass navigation capsule now provides 32 logical pixels for tab artwork and keeps the selection dot inside its own strip. Check Home, Library, Game Pass, Store and Friends at 100%, 125% and 150% scaling, including the Friends unread badge.

## 0.3.0.21

The white pixel mark has no backplate. Liquid Glass uses 56 logical pixels for both header capsules. Select the status capsule with A or tap it. Up and Down select a row, A applies, B or a tap outside dismisses. Radio changes use the same Windows controls as Connections. Power opens the system menu. Reflections settle after 2.4 seconds and the artwork drifts without rotation.

## 0.3.0.20

Liquid Glass groups network, battery, clock, Settings and Power inside one 44-pixel capsule on the standard header. Separate controller focus and tap targets remain. A shared compositor gradient moves the edge reflections slowly unless reduced motion is active.

## 0.3.0.19

The header shows the packaged Scarlett logo in place of the profile name and initial. The saved profile and Windows account are unchanged. Liquid Glass uses a shared height of 44 logical pixels across the header, including the download indicator.

## 0.3.0.18

Settings and Power use the same frosted material as the other header controls, including Glass transparency. Their idle outline returns when focus leaves. The System tab uses glass rows in Quick access. Library tiles for adding games, apps and emulated games follow the glass tint.

## 0.3.0.17

Settings → Appearance → Glass transparency adjusts tint in 5% steps. 0% is opaque, 50% is the original tint strength, and 100% retains a light contrast tint. Settings previews the change immediately. Reopen Quick access or the game menu to see the new tint. Blur radius and foreground text are unchanged.

## 0.3.0.16

Liquid Glass Friends filters use half their measured height for the corner radius. Check short and long labels, selected and signed-out services, and changes to interface size.

## 0.3.0.15

The full Liquid Glass menu prepares a blurred still of the foreground game before requesting focus. On return the picture remains until the game has focus or the bounded handoff expires. Verify Ctrl+Shift+M with Hades II twice in a row, from gameplay and the title screen, including Resume and closing with the same shortcut. Check that no launcher or blank frame appears. Exclusive fullscreen and games blocking capture may still behave differently.

## 0.3.0.14

Liquid Glass now uses in-app acrylic for Settings and sizes header corners to half the measured height. Full game menus soften the opening frame. Quick access over a recognized foreground game blurs only its panel area, aligned to the selected side. These frames stay in memory and are not continuously refreshed. Where capture is unavailable a darker tint preserves contrast. Brightness and volume share the menu backdrop. Verify both layouts, both sides, and the plain appearance with Liquid Glass off.

## 0.3.0.13

Settings → Appearance → Liquid Glass rebuilds the shell with your current theme. The compositor filters the app's own backdrop. In 0.3.0.13 the glass brush did not sample external windows. The separate Game Bar widget retains its own rendering. Some devices may use a solid fallback. Test cover changes in Home, Library and the Store, switch glow, both sides of Quick access and Reduce motion. Disable the switch to return to the ordinary materials.

## 0.3.0.12

Settings → In game → Overlay position sets the Quick access side. The Claw EX defaults to Right. Check both positions over Home and a game, including controller entry into the outer brightness and volume column, the editor and pickers. The keyboard shortcut and full-screen layout stay unchanged.

## 0.3.0.11

Open the Power tile (MSI Claw) for profile watts, Endurance, XeSS FG and controller mode. Endurance pauses manual writes for this helper session. Turning it off restores the recovery state and reapplies the active profile. A profile without a target can leave automatic control in effect.

Test each physical button with different single and double actions under Performance. Check Quick access alone over Home and a game, then map Game Bar explicitly. The quick button checks for an overlapping system launch and may briefly show Game Bar before closing it. Test desktop Win+G separately.
