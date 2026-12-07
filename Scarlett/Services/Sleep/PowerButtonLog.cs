using System;
using System.IO;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// Logging for the power button code, which runs in two processes. Inside Scarlett lines go to the normal log;
    /// the daemon writes its own PowerButton.log next to it, because DebugLogger keeps the file's size in memory and
    /// rotates it, which two processes can't share.
    /// </summary>
    internal static class PowerButtonLog
    {
        private const long MaxBytes = 512 * 1024;
        private static readonly object Gate = new();
        private static string? _file;

        /// <summary>Called once at the start of the daemon process.</summary>
        public static void UseOwnFile(string path) => _file = path;

        public static void Log(string message)
        {
            string text = "[PowerButton] " + message;
            if (_file is not string file) { DebugLogger.Log(text); return; }
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    var info = new FileInfo(file);
                    if (info.Exists && info.Length > MaxBytes) File.Move(file, Path.ChangeExtension(file, ".old.log"), overwrite: true);
                    File.AppendAllText(file, $"[{DateTime.Now:HH:mm:ss.fff}] {text}\n");
                }
                catch { /* logging must never break the daemon */ }
            }
        }
    }
}
