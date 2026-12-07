using Scarlett.Models;
using Scarlett.Services.Library;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// <see cref="LaunchIdentity"/> on this PC: reads shortcuts, knows where Steam games are installed and which folders
    /// are shared by many programs. Used wherever Scarlett decides which processes are a game's.
    /// </summary>
    internal static class GameIdentity
    {
        private static readonly ConcurrentDictionary<string, string?> Shortcuts = new(StringComparer.OrdinalIgnoreCase);

        private static readonly string[] SharedFolders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        }.Where(folder => folder.Length > 0).ToArray();

        private static readonly string WindowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        /// <summary>The program a shortcut points at (read once per shortcut), or null.</summary>
        public static string? ResolveShortcut(string lnk) => Shortcuts.GetOrAdd(lnk, ShortcutTarget.Resolve);

        /// <summary>The folder the title's processes run from, or null when it isn't known or is shared with other programs.</summary>
        public static string? Folder(Game game) => LaunchIdentity.InstallDir(game, ResolveShortcut, SteamFolder, IsShared);

        /// <summary>The exact programs a title added by hand runs as.</summary>
        public static IReadOnlyList<string> Programs(Game game) => LaunchIdentity.Programs(game, ResolveShortcut);

        public static bool IsShared(string folder) => LaunchIdentity.IsSharedFolder(folder, SharedFolders, WindowsFolder);

        /// <summary>
        /// Whether a program can be noted as what a title runs as: a real program outside Windows' own folder (never a
        /// system program that happened to show a window during the launch).
        /// </summary>
        public static bool CanRunAs(string? path) =>
            path != null && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && !LaunchIdentity.IsSharedFolder(Path.GetDirectoryName(path) ?? "", Array.Empty<string>(), WindowsFolder);

        /// <summary>Where the Steam game behind a Steam shortcut added by hand is installed.</summary>
        private static string? SteamFolder(string appId) =>
            LibraryService.Games.Concat(LibraryService.Apps)
                .FirstOrDefault(game => game.Source == GameSource.Steam && game.SourceId == appId)?.InstallDir;
    }
}
