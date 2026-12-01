using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace OdySee.Games.Pipelines
{
    /// <summary>
    /// Keeps a game's window frameless and exactly on its monitor while a session runs.
    /// wiz3D's DirectX 10/11 path turns a full-screen swap chain into a window (its full-screen emulation; the profile setting that
    /// turns it off is read only after the game's swap chain exists). GTA V then sat in a normal window with a title bar: its
    /// client area was 3834 × 2120 at 3,37 for a 3840 × 2160 woven picture, so Windows shrank and shifted the weave and the 3D broke
    /// (2026-11-30). Frameless at the monitor's size, the picture lands pixel for pixel, and because it is still a window,
    /// OdySee's Ctrl+Alt+O panel can show over it (exclusive full screen hides every other window).
    /// </summary>
    public static class WindowFit
    {
        /// <summary>Watches <paramref name="processName"/> (without .exe) until the game has quit (or 10 minutes without it).</summary>
        public static void Watch(string processName, Action<string> log)
        {
            new Thread(() => Run(processName, log)) { IsBackground = true, Name = "WindowFit " + processName }.Start();
        }

        private static void Run(string name, Action<string> log)
        {
            try { SetThreadDpiAwarenessContext(new IntPtr(-4)); } catch { }   // physical pixels on every monitor
            var giveUp = DateTime.UtcNow.AddMinutes(10);
            bool seen = false; int fits = 0;
            while (true)
            {
                IntPtr win = IntPtr.Zero; bool running = false;
                try
                {
                    foreach (var p in Process.GetProcessesByName(name))
                        using (p) { running = true; if (win == IntPtr.Zero && p.MainWindowHandle != IntPtr.Zero) win = p.MainWindowHandle; }
                }
                catch { }
                if (!running) { if (seen || DateTime.UtcNow > giveUp) return; Thread.Sleep(1000); continue; }
                seen = true;
                if (win != IntPtr.Zero && Fit(win, out string what))
                {
                    fits++;
                    if (fits == 1) log?.Invoke($"{name}: window made frameless at the screen's size ({what}): the framed window shrank the woven picture");
                    else if (fits % 10 == 0) log?.Invoke($"{name}: window fitted to the screen again ({fits}×)");
                }
                Thread.Sleep(1000);
            }
        }

        /// <summary>True when the window had a frame (or was off its monitor) and was fitted.</summary>
        private static bool Fit(IntPtr h, out string what)
        {
            what = null;
            if (IsIconic(h) || !IsWindowVisible(h)) return false;
            int style = GetWindowLong(h, GWL_STYLE);
            if ((style & WS_CAPTION) != WS_CAPTION) return false;   // exclusive full screen or already frameless: leave it
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(MonitorFromWindow(h, 2), ref mi) || !GetWindowRect(h, out var r)) return false;
            var m = mi.rcMonitor;
            int mw = m.R - m.L, mh = m.B - m.T;
            if (r.R - r.L < mw * 8 / 10 || r.B - r.T < mh * 8 / 10) return false;   // a small dialog or launcher, not the game's picture
            SetWindowLong(h, GWL_STYLE, (style & ~(WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX)) | WS_POPUP);
            SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) & ~(WS_EX_DLGMODALFRAME | WS_EX_WINDOWEDGE | WS_EX_CLIENTEDGE));
            SetWindowPos(h, IntPtr.Zero, m.L, m.T, mw, mh, SWP_FRAMECHANGED | SWP_NOZORDER | SWP_NOACTIVATE);
            what = $"{mw}×{mh} at {m.L},{m.T}";
            return true;
        }

        private const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
        private const int WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000, WS_SYSMENU = 0x00080000, WS_MINIMIZEBOX = 0x00020000,
            WS_MAXIMIZEBOX = 0x00010000, WS_POPUP = unchecked((int)0x80000000);
        private const int WS_EX_DLGMODALFRAME = 0x1, WS_EX_WINDOWEDGE = 0x100, WS_EX_CLIENTEDGE = 0x200;
        private const uint SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    }
}
