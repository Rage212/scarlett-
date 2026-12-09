# Scarlett Studio Preview

Windows 11 x64 test package based on Scarlett 0.2.2. It uses the separate package names `Rage212.ScarlettStudio` and `Rage212.ScarlettStudioWidget`. It opens in Desktop Mode and uses the `scarlett-studio:` protocol. The preview has no in-app update feed. Close any other Scarlett instance before testing handheld hardware controls.

## Install with Scarlett Studio Setup

Download [Scarlett Studio Setup x64](https://github.com/Rage212/scarlett-/actions/runs/48318272082/artifacts/16294285564) from GitHub Actions. Extract the downloaded archive, then double-click `ScarlettStudioSetup-0.2.2-x64.exe`. Choose **Install Scarlett Studio**, then **Install**. Review the Windows approval prompt and choose **Open Scarlett Studio** when setup finishes. Setup installs the framework dependencies, app, and widget. Open **Settings → Appearance Studio → Edit appearance**.

Leave your current Scarlett installed. The installer targets only the Studio package identities. Each test build uses a temporary Studio signing certificate.

## Manual MSIX installation

1. Obtain the archive from the successful GitHub Actions run and extract it to a folder. Use the certificate from that same archive. A new Actions build may use a different preview certificate.
2. If you trust this build, import the included public `Scarlett.cer` into **Local Computer → Trusted People**. Windows requires administrator approval for that store.
3. From the extracted folder, run these commands in Windows PowerShell as the user who will use the app.

   ```powershell
   $dependencies = @(Get-ChildItem .\Dependencies -File | Where-Object Extension -in '.appx', '.msix' | ForEach-Object FullName)
   $app = (Get-ChildItem .\Scarlett_*.msix).FullName
   $widget = (Get-ChildItem .\ScarlettWidget_*.msix).FullName
   if ($dependencies.Count) {
       Add-AppxPackage -Path $app -DependencyPath $dependencies
       Add-AppxPackage -Path $widget -DependencyPath $dependencies
   } else {
       Add-AppxPackage -Path $app
       Add-AppxPackage -Path $widget
   }
   ```

4. Launch **Scarlett Studio Preview** from Start. Complete initial setup, then open **Settings → Appearance Studio → Edit appearance**.

## Test on the Ally X

- Preview Aurora and OLED, then cancel. Confirm the last saved appearance returns. Repeat and apply, close Scarlett, and restart. Confirm the applied colours persist.
- Edit accent and focus colour with the D-pad and touch. Enable advanced surfaces, try a low-contrast combination, and check that Scarlett retains the valid draft. Test controller navigation and touch on light and dark game artwork.
- Try Large and Compact library density on a large library. Verify that the selected title remains reachable and that the existing LB/RB navigation, sidebar, and launch actions work.
- Save and duplicate a profile under different names. Rename, reorder, and delete a saved profile. Export JSON and import it into a draft. Cancel a second import and verify the current profile remains applied.
- Import a small PNG or JPEG as wallpaper. Try Home, Library, fit and fill. Export the bundle, then import it into a draft and verify that the sample works before applying. JSON export carries settings; ZIP export also carries the wallpaper. Files are capped at 8 MB and 16 megapixels. The preview stores up to 96 MB of managed wallpaper assets in its private data folder.
- Test reduced motion with Windows animations on and off. Change the HUD position, size and background opacity, and verify the widget highlights match the current palette. Adjust interface sound volume while game volume stays constant. Open and close Quick Access repeatedly over a game and confirm focus and controller recovery.
- Where Windows offers the preview as an Xbox Mode home app, test Xbox Mode separately and record the Windows version. If entering Xbox Mode produces a device reboot, keep testing in Desktop Mode and record the timestamp and System event 1074, BugCheck 1001, Kernel-Power 41, or EventLog 6008 as applicable. Check normal display-off and wake separately.

## Restore the original appearance

Apply the **Original Scarlett** preset in Appearance Studio. If the preview cannot open, close it and move `appearance-studio.json` and `appearance-studio.json.backup` out of its `LocalState` directory. Find the directory with:

```powershell
$package = Get-AppxPackage -Name Rage212.ScarlettStudio
Join-Path $env:LOCALAPPDATA "Packages\$($package.PackageFamilyName)\LocalState"
```

To force the original appearance even before completing the preview's onboarding, create a fresh `appearance-studio.json` in that preview folder containing:

```json
{"version":1,"active":null,"profiles":[]}
```

Leave the regular Scarlett installation's files in place. The preview launch trace is in its package's `LocalCache\Local\Scarlett\LaunchTrace.log`.
