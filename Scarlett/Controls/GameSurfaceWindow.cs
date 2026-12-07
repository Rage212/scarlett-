using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Scarlett.Services;
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace Scarlett.Controls
{
    /// <summary>A native, non-activating popup with WinUI content. The game stays in the foreground.</summary>
    internal sealed class GameSurfaceWindow : IDisposable
    {
        private const string ClassName = "ScarlettGameSurface";
        private const uint Popup = 0x80000000;
        private const uint Topmost = 0x00000008, ToolWindow = 0x00000080, NoRedirectionBitmap = 0x00200000, NoActivate = 0x08000000;
        private const uint ShowWindowFlag = 0x0040, NoActivateFlag = 0x0010;
        private static readonly IntPtr TopmostWindow = new(-1);
        private static readonly WindowProc Procedure = OnWindowMessage;
        private static bool _registered;

        private readonly DesktopWindowXamlSource _source;
        // The overlay is drawn at the same interface size as the launcher, for the display the game is on.
        private readonly Microsoft.UI.Xaml.Controls.Border _frame = new();
        private readonly IntPtr _hwnd;

        public GameSurfaceWindow()
        {
            var instance = GetModuleHandle(null);
            if (!_registered)
            {
                var windowClass = new WindowClass
                {
                    Procedure = Procedure,
                    Instance = instance,
                    Cursor = LoadCursor(IntPtr.Zero, new IntPtr(32512)), // IDC_ARROW
                    Name = ClassName,
                };
                if (RegisterClass(ref windowClass) == 0) throw new Win32Exception();
                _registered = true;
            }

            _hwnd = CreateWindowEx(NoActivate | NoRedirectionBitmap | ToolWindow | Topmost, ClassName, "Scarlett game overlay", Popup,
                0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) throw new Win32Exception();
            try
            {
                int disableTransitions = 1;
                DwmSetWindowAttribute(_hwnd, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, ref disableTransitions, sizeof(int));
                _source = new DesktopWindowXamlSource();
                _source.Initialize(Win32Interop.GetWindowIdFromWindow(_hwnd));
                var host = new InterfaceScaleHost();
                host.Children.Add(_frame);
                _source.Content = host;
                PointerHider.Watch(host);
            }
            catch
            {
                DestroyWindow(_hwnd);
                throw;
            }
        }

        public UIElement? Content { get => _frame.Child; set => _frame.Child = value; }
        public IntPtr Handle => _hwnd;
        public bool IsOnScreen => !LaunchMonitor.IsCloaked(_hwnd) && LaunchMonitor.IsAlive(_hwnd);

        public void ShowOver(IntPtr targetWindow)
        {
            var display = DisplayArea.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(targetWindow), DisplayAreaFallback.Nearest);
            RectInt32 bounds = Services.DevPreview.DemoBounds ?? display.OuterBounds;
            // Prepare the native and XAML bounds while hidden. Showing changes only z-order and visibility.
            SetWindowPos(_hwnd, TopmostWindow, bounds.X, bounds.Y, bounds.Width, bounds.Height, NoActivateFlag);
            _source.SiteBridge.MoveAndResize(new RectInt32(0, 0, bounds.Width, bounds.Height));
            _source.SiteBridge.Show();
            SetWindowPos(_hwnd, TopmostWindow, 0, 0, 0, 0, ShowWindowFlag | NoActivateFlag | 0x0001 | 0x0002);
            PointerHider.WindowShown("game overlay");
        }

        public void Hide() => ShowWindow(_hwnd, 0 /* SW_HIDE */);

        public void Dispose()
        {
            _source.Dispose();
            DestroyWindow(_hwnd);
        }

        private static IntPtr OnWindowMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
        {
            if (message is 0x0021 /* WM_MOUSEACTIVATE */ or 0x024B /* WM_POINTERACTIVATE */) return new IntPtr(3);
            if (message == 0x0014 /* WM_ERASEBKGND */) return new IntPtr(1);
            return DefWindowProc(hwnd, message, wParam, lParam);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WindowClass
        {
            public uint Style;
            public WindowProc Procedure;
            public int ClassExtra, WindowExtra;
            public IntPtr Instance, Icon, Cursor, Background;
            public string? Menu, Name;
        }

        private delegate IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClass(ref WindowClass windowClass);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
