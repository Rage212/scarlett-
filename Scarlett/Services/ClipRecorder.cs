using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// Keeps the last few seconds of the game on screen (10 frames a second, 480 x 270 JPEGs in memory) so Quick
    /// Resume can show a short clip of where you left a suspended game. Records only while a game is in front, and
    /// only when the "Gameplay clips" setting is on. About 1-3 MB of memory; a few milliseconds of CPU per frame.
    /// </summary>
    internal static class ClipRecorder
    {
        public const int Fps = 10, Width = 480, Height = 270, ClipSeconds = 3;

        private sealed record Frame(DateTime At, byte[] Jpeg);

        private static readonly LinkedList<Frame> _frames = new();
        private static readonly object _lock = new();
        private static Thread? _thread;
        private static readonly ManualResetEventSlim DisplayAwake = new(initialState: true);

        internal static void SetDisplaySleeping(bool sleeping)
        {
            if (sleeping) DisplayAwake.Reset();
            else DisplayAwake.Set();
        }
        private static int _pid, _checkedPid;
        private static bool _checkedIsGame;
        private static DateTime _checkedAt;

        public static void Start()
        {
            if (_thread != null) return;
            _thread = new Thread(Run) { IsBackground = true, Name = "Scarlett clips", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        private static void Run()
        {
            Thread.Sleep(5000); // let Scarlett finish starting first
            while (true)
            {
                DisplayAwake.Wait();
                var started = DateTime.UtcNow;
                try { Step(); }
                catch (Exception ex) { DebugLogger.Log("[Clips] " + ex.Message); Thread.Sleep(2000); }
                int wait = 1000 / Fps - (int)(DateTime.UtcNow - started).TotalMilliseconds;
                Thread.Sleep(Math.Max(10, wait));
            }
        }

        /// <summary>Scarlett is drawing over the game (in-game menu, loading screen): don't record that.</summary>
        public static volatile bool MenuOver, LoadingOver;

        private static void Step()
        {
            var settings = SettingsStore.Data;
            if (MenuOver || LoadingOver) { Thread.Sleep(100); return; } // keep what we have
            if (!settings.ClipsRecord) { Clear(); Thread.Sleep(1000); return; }
            int pid = GameSession.ForegroundProcessId;
            if (pid != _checkedPid || DateTime.UtcNow - _checkedAt > TimeSpan.FromSeconds(3))
            {
                _checkedPid = pid; _checkedAt = DateTime.UtcNow;
                _checkedIsGame = pid != 0 && pid != Environment.ProcessId && Power.PowerService.GameForForegroundProcess(pid) != null;
            }
            if (!_checkedIsGame)
            {
                Thread.Sleep(400); // Scarlett or the desktop is in front: keep what we have, don't record
                return;
            }
            if (pid != _pid) { Clear(); _pid = pid; } // another game: start over

            var jpeg = Grab();
            if (jpeg == null) return;
            var keep = TimeSpan.FromSeconds(settings.QuickResumeClipOffset + ClipSeconds + 1);
            lock (_lock)
            {
                _frames.AddLast(new Frame(DateTime.UtcNow, jpeg));
                while (_frames.First != null && DateTime.UtcNow - _frames.First.Value.At > keep) _frames.RemoveFirst();
            }
        }

        private static void Clear() { lock (_lock) _frames.Clear(); _pid = 0; }

        /// <summary>Reuse the last unobstructed frame recorded for the game.</summary>
        private static byte[]? _lastPixels;
        private static DateTime _lastPixelsAt;
        private static int _lastPixelsPid;

        /// <summary>
        /// The game's last frame (480 x 270 BGRA, from just before Scarlett drew over it), blurred: for behind the
        /// in-game menu. Null if there's no recent frame of this game.
        /// </summary>
        public static byte[]? LatestBlurred(IReadOnlyCollection<int> pids, int radius = 5)
        {
            byte[] px;
            lock (_lock)
            {
                if (_lastPixels == null || !pids.Contains(_lastPixelsPid) || DateTime.UtcNow - _lastPixelsAt > TimeSpan.FromMinutes(2)) return null;
                px = (byte[])_lastPixels.Clone();
            }
            var tmp = new byte[px.Length];
            for (int pass = 0; pass < 3; pass++) // three box blurs ≈ a Gaussian blur
            {
                BoxBlur(px, tmp, Width, Height, radius, horizontal: true);
                BoxBlur(tmp, px, Width, Height, radius, horizontal: false);
            }
            return px;
        }

        private static void BoxBlur(byte[] src, byte[] dst, int w, int h, int r, bool horizontal)
        {
            int lines = horizontal ? h : w, len = horizontal ? w : h;
            int step = horizontal ? 4 : w * 4, lineStep = horizontal ? w * 4 : 4;
            int window = 2 * r + 1;
            for (int line = 0; line < lines; line++)
            {
                int start = line * lineStep;
                for (int c = 0; c < 3; c++)
                {
                    int sum = 0;
                    for (int i = -r; i <= r; i++) sum += src[start + Math.Clamp(i, 0, len - 1) * step + c];
                    for (int i = 0; i < len; i++)
                    {
                        dst[start + i * step + c] = (byte)(sum / window);
                        sum += src[start + Math.Min(i + r + 1, len - 1) * step + c] - src[start + Math.Max(i - r, 0) * step + c];
                    }
                }
                for (int i = 0; i < len; i++) dst[start + i * step + 3] = 255;
            }
        }

        public static byte[]? LatestFrame(IReadOnlyCollection<int> pids)
        {
            lock (_lock)
                return pids.Contains(_pid) && _frames.Last is { Value: var frame } &&
                    DateTime.UtcNow - frame.At < TimeSpan.FromMinutes(2) ? frame.Jpeg : null;
        }

        /// <summary>
        /// Save the clip for a game being suspended: the 3 seconds that end the configured offset before the last
        /// recorded frame (the moment you left the game). Returns the folder of numbered JPEGs, or null.
        /// </summary>
        public static string? SaveClip(string key)
        {
            List<Frame> frames;
            lock (_lock) frames = _frames.ToList();
            if (frames.Count < Fps) return null;
            var last = frames[^1].At;
            var end = last - TimeSpan.FromSeconds(SettingsStore.Data.QuickResumeClipOffset);
            var start = end - TimeSpan.FromSeconds(ClipSeconds);
            if (start < frames[0].At) { start = frames[0].At; end = start + TimeSpan.FromSeconds(ClipSeconds); } // played less than that: earliest 3 s
            var pick = frames.Where(f => f.At >= start && f.At <= end).ToList();
            if (pick.Count < Fps) return null;
            try
            {
                var dir = Path.Combine(Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path, "quickresume",
                    string.Concat(key.Select(c => char.IsLetterOrDigit(c) ? c : '_')) + "-clip");
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                Directory.CreateDirectory(dir);
                for (int i = 0; i < pick.Count; i++) File.WriteAllBytes(Path.Combine(dir, $"{i:000}.jpg"), pick[i].Jpeg);
                Clear();
                return dir;
            }
            catch (Exception ex) { DebugLogger.Log("[Clips] save failed: " + ex.Message); return null; }
        }

        /// <summary>The frames of a saved clip, in order.</summary>
        public static List<string> Frames(string? dir) =>
            dir != null && Directory.Exists(dir) ? Directory.GetFiles(dir, "*.jpg").OrderBy(f => f).ToList() : new List<string>();

        private static byte[]? Grab()
        {
            int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
            IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, Width, Height);
            var pixels = new byte[Width * Height * 4];
            try
            {
                var old = SelectObject(mem, bmp);
                SetStretchBltMode(mem, 4 /*HALFTONE*/);
                SetBrushOrgEx(mem, 0, 0, IntPtr.Zero);
                bool ok = StretchBlt(mem, 0, 0, Width, Height, screen, 0, 0, sw, sh, 0x00CC0020 /*SRCCOPY*/);
                SelectObject(mem, old);
                if (!ok) return null;
                var info = new BITMAPINFOHEADER { biSize = 40, biWidth = Width, biHeight = -Height, biPlanes = 1, biBitCount = 32 };
                if (GetDIBits(mem, bmp, 0, Height, pixels, ref info, 0) == 0) return null;
            }
            finally
            {
                DeleteObject(bmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen);
            }
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255; // GDI leaves alpha at 0
            lock (_lock) { _lastPixels = pixels; _lastPixelsAt = DateTime.UtcNow; _lastPixelsPid = _pid; }
            return EncodeJpeg(pixels);
        }

        private static byte[] EncodeJpeg(byte[] bgra)
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var options = new Windows.Graphics.Imaging.BitmapPropertySet
            {
                ["ImageQuality"] = new Windows.Graphics.Imaging.BitmapTypedValue(0.7f, Windows.Foundation.PropertyType.Single),
            };
            var encoder = Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.JpegEncoderId, stream, options).AsTask().GetAwaiter().GetResult();
            encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
                (uint)Width, (uint)Height, 96, 96, bgra);
            encoder.FlushAsync().AsTask().GetAwaiter().GetResult();
            var bytes = new byte[stream.Size];
            using var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0));
            reader.LoadAsync((uint)stream.Size).AsTask().GetAwaiter().GetResult();
            reader.ReadBytes(bytes);
            return bytes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bmp, int start, int lines, byte[] bits, ref BITMAPINFOHEADER info, int usage);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);
        [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
    }
}
