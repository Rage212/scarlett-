using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// The game behind the in-game menu: a half-size copy of the game's screen, taken just before the menu shows (so
    /// none of Scarlett is in it) and lightly blurred off the UI thread. Half size keeps the blur cheap and still sharp
    /// enough that a light blur reads as softness rather than low resolution. A 1080p screen is 960 × 540 here: 2 MB.
    /// </summary>
    internal sealed class MenuBackdrop
    {
        /// <summary>The copy is never wider than this, whatever the screen (a 4K TV would otherwise cost 8 MB).</summary>
        private const int MaxWidth = 1280;
        internal const int GlassRadius = 16;
        internal bool IsBlurred => _blurred;

        public int Width { get; }
        public int Height { get; }
        /// <summary>BGRA, top row first.</summary>
        public byte[] Pixels { get; }
        private bool _blurred;

        public MenuBackdrop(int width, int height, byte[] pixels)
        {
            Width = width;
            Height = height;
            Pixels = pixels;
        }

        /// <summary>
        /// Copy the screen the window is on, at half size, the way ClipRecorder grabs its frames (GDI, so it works for
        /// the same games). Null when it can't. Any thread; a few milliseconds.
        /// </summary>
        public static MenuBackdrop? Capture(IntPtr window) => CaptureRegion(window, 0, 0, false);

        internal static MenuBackdrop? CaptureRegion(IntPtr window, int card, int margin, bool right)
        {
            try
            {
                int x = 0, y = 0, sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
                var monitor = window != IntPtr.Zero ? MonitorFromWindow(window, 2 /* MONITOR_DEFAULTTONEAREST */) : IntPtr.Zero;
                var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
                if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
                {
                    x = info.Left; y = info.Top; sw = info.Right - info.Left; sh = info.Bottom - info.Top;
                }
                if (sw <= 0 || sh <= 0) return null;
                if (card > 0)
                {
                    var strip = QuickMenu.GlassStrip(sw, card, margin, right);
                    x += strip.X;
                    sw = strip.Width;
                    if (margin > 0 && margin < sh/2) { y += margin; sh -= 2*margin; }
                }
                int w = Math.Min(MaxWidth, Math.Max(1, sw / 2)), h = Math.Max(1, (int)Math.Round((double)sh * w / sw));
                IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, w, h);
                var pixels = new byte[w * h * 4];
                try
                {
                    var old = SelectObject(mem, bmp);
                    SetStretchBltMode(mem, 4 /*HALFTONE*/);
                    SetBrushOrgEx(mem, 0, 0, IntPtr.Zero);
                    bool ok = StretchBlt(mem, 0, 0, w, h, screen, x, y, sw, sh, 0x00CC0020 /*SRCCOPY*/);
                    SelectObject(mem, old);
                    if (!ok) return null;
                    var header = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
                    if (GetDIBits(mem, bmp, 0, h, pixels, ref header, 0) == 0) return null;
                }
                finally
                {
                    DeleteObject(bmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen);
                }
                for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255; // GDI leaves alpha at 0
                return new MenuBackdrop(w, h, pixels);
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[GameMenu] screen copy failed: " + ex.Message);
                return null;
            }
        }

        /// <summary>Blur in place (once): three box blurs, close to a Gaussian. Radius in pixels of this copy; 0 leaves it sharp.</summary>
        public void Blur(int radius)
        {
            if (_blurred || radius <= 0) return;
            _blurred = true;
            var tmp = new byte[Pixels.Length];
            for (int pass = 0; pass < 3; pass++)
            {
                ClipRecorder.BoxBlur(Pixels, tmp, Width, Height, radius, horizontal: true, parallel: true);
                ClipRecorder.BoxBlur(tmp, Pixels, Width, Height, radius, horizontal: false, parallel: true);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int Size;
            public int Left, Top, Right, Bottom;
            public int WorkLeft, WorkTop, WorkRight, WorkBottom;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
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
