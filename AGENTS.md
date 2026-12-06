# Scarlett Falcon

Scarlett is a Windows 11 WinUI launcher. `Scarlett/Pages` contains the shell and its controller navigation. `Scarlett/Services` contains device-specific capabilities and shared services. `ScarlettWidget` builds the separate Command Center widget. See [development status](DEVELOPMENT_STATUS.md) for the active branch, roadmap and next task.

Check the working tree and fetch the current branch before changing it. Preserve local changes and keep stage checkpoints separate. Keep signing material and user data out of source control.

Run `dotnet test Scarlett.Tests/Scarlett.Tests.csproj --configuration Release` and `python scripts/check-translations.py`. Use the Build workflow to validate WinUI/XAML and the widget on Windows x64. A compilation pass still requires a packaged-startup check. Retain both package identities, publisher compatibility and the fork-only release feed. Signing uses the existing GitHub workflow secrets. Publish only after validating the combined release.

See [plugin developer documentation](docs/plugin-development.md) for the declarative catalogue and supported permissions. Use [the Ally X Enhanced Sleep procedure](docs/enhanced-sleep-testing.md) for physical sleep and wake tests. Record device-specific results and open limitations in the development status.
