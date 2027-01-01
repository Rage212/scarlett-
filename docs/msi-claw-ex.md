# MSI Claw 8 EX AI+ (CG3EM) — experimental port

Base: upstream Scarlett 0.3.0 (f1f5d238). This branch is not a hardware-validated release.

## What's implemented

- Exact MSI CG3EM / MS-1T91 detection and experimental setup option.
- PL1 8–35 W, PL2 10–45 W, minimum PL1 + 2 W. Scarlett's Manual/13/17/25 W limits and game presets use the MSI_ACPI backend.
- Two-fan automatic / high cooling control, retaining firmware ceiling and never lowering duties.
- 60/80/100% charge limits; CPU temperature read-back.
- Stick and ABXY lighting: static, breathing, cycle and rainbow via the vendor HID configuration slice. Changes are RAM-only and verified by rereading the lighting block.
- Standard Scarlett launcher, game library and normal XInput navigation. No override of the MSI controller, BIOS or drivers.

## How to test the experimental branch

1. Build via upstream's Windows package script with Visual Studio UWP + C++ workloads and .NET 9, or use a successful build artifact if one is provided. A local/fork certificate is not upstream's. Back up your Scarlett settings before installing; don't remove the existing package unless required by the install.
2. Keep MSI Center M available for rollback. Set it to Manual at a known manufacturer-supported limit (e.g. 17 W / 19 W).
3. Close any ClawConfigurator, ClawTweaks, Handheld Companion or other program writing the same hardware. Scarlett now stops the known MSI Center M supervising task and its server processes automatically, when you approve the handoff. It leaves the task enabled so normal startup can recover after a forced stop or reboot.
4. In Scarlett choose Scarlett performance control and approve the session helper UAC prompt. If the probe fails, no power command will run. If the app restarts, choose control again to restart the helper.
5. Test 13 W and 17 W under load first, confirm readings in an independent tool, then test charge and fan auto/high. Check read-back and sleep/wake. A logged request is not proof of a hardware result.
6. Give control back to MSI Center M or close Scarlett; the helper restarts the MSI task if it stopped a running instance. Verify factory behavior. The helper tries to restore captured power and auto cooling at handoff or normal parent exit; on forced termination/reboot, use MSI Center M to verify/reset.

The firmware helper accepts only fixed validated operations over a per-session local pipe. It uses native MSI_ACPI WMI (Get/Set_SlaveBattery; Get/Set_AP; Get/Set_Fan; Get_Temperature). Device identity and competing programs are checked; no raw registers, firmware flashing, persistent privileged service or broad BIOS writes.

## Still requires actual device work

No real Windows/Claw hardware is attached to this development environment. The first Claw implementation deliberately does not claim full support: no dedicated quick settings/Center M button interception or M1/M2 remapping, no gyro/IMU, haptic strength, Intel IGCL tuning, separate fan curve editor, GPU temperature/fan RPM decoding or Claw-specific Enhanced Sleep controller restart. Controller mode stays as firmware/MSI set it. Upstream Quick Resume and ordinary Windows sleep are separate from those experimental device-specific capabilities.

Protocol facts: https://github.com/Stev3FrencH/ClawConfigurator/blob/fdb2e3acfbafe94a584425f1185a616d0e329c42/docs/hardware-notes.md . Tested source model in that project is CG3EM/MS-1T91, BIOS E1T91IMS.10A. Recheck after updates. The Scarlett integration itself needs tests on the real device.

## Optional Claw Tweaks integration (0.3.0.3)

- Settings → Performance → Claw Tweaks device controls downloads the official 1.0.9.6 setup with pinned size and SHA-256, or opens the already-installed upstream app. Its setup still asks for authorization and any drivers; no third-party binary is redistributed in Scarlett.
- Scarlett releases its session helper and disables its own frame limiter before starting setup. Its direct Claw hardware writer is blocked while the upstream package is detected or its helper is running. Do not start other device-control apps alongside Claw Tweaks.
- Configure Claw Tweaks to hide MSI Center M using its own setup. In Claw Tweaks' Controller → Front Buttons, select a custom keyboard shortcut Ctrl+Shift+M for the button that should open Scarlett's menu. Keep the Claw Tweaks QAM on the other button or a double press. This is a user-configured mapping, not native button interception.
- Claw Tweaks itself owns its power profiles, fan curves, Intel driver settings, controller/gyro, FPS limiter, RGB, charge limiting, overlays, and other device features. Scarlett does not port the UI or private helper protocol. In Xbox Full Screen Experience, Claw Tweaks documents its QAM as requiring its virtual controller.
- To return to native Scarlett device control, use Claw Tweaks' own uninstall/restore procedures, restart Windows, and select Scarlett in Performance. The upstream software is independently distributed and licensed AGPLv3: https://github.com/enterTheVoidCode/ClawTweaks . No upstream source or branding assets were copied.
- Test installer, MSI hide/restore, button shortcut, QAM in games/Xbox mode, and rollback on actual hardware before considering the integration stable.

Build version: 0.3.0.4 (fork experimental). Install this build once from the fork's release page, then choose Experimental under Settings → Updates and about. Both channels check Rage212/scarlett- (Stable only offers non-prereleases; none are planned yet). The original 0.3.0.1 updater checks upstream and cannot see this release. Each experimental installer may need one Windows approval for its signing certificate if a persistent fork signing certificate has not been set up.

## Enhanced Sleep (0.3.0.4)

Experimental power button support for detected CG3EM/MS-1T91 only. Toggle Settings → Sleep → Enhanced sleep off and on, approve the existing trace setup if requested, and sign out/in if prompted. Put the device to sleep and wake it with the physical button. Wait two seconds after waking, then press again within 30 seconds. A real readable button event confirms trace ownership; otherwise the daemon restores Windows' previous power button action. The button source is stored separately from Ally/Legion. The Windows trace permissions, existing daemon watchdog and plan restore guard remain in use. Scarlett's own Sleep action is available independently. Dark-screen download mode is intentionally disabled on Claw, and controller restart is still unsupported. This has not been verified on physical Claw hardware.
