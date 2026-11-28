using System.Runtime.InteropServices;

namespace OdySee.Convert
{
    /// <summary>
    /// Embedded in the Hub's window, the view reaches up to the window's top edge: it draws the title bar's buttons itself
    /// (full screen, minimize, maximize / restore, close) over the picture, and the empty top strip drags the window
    /// (double click: maximize). The host carries out <see cref="WindowCommand"/>.
    /// </summary>
    public sealed unsafe partial class LibraryView
    {
        /// <summary>Embedded: a title-bar button was clicked: "full", "min", "max" or "close".</summary>
        public event Action<string> WindowCommand;

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr h);

        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr inst, IntPtr id);

        /// <summary>Embedded: the window edge under (x, y) as a hit-test code (left 10 … bottom-right 17), 0 inside or when maximized.</summary>
        private int EdgeAt(int x, int y)
        {
            if (!Embedded || IsZoomed(Root)) return 0;
            int band = (int)(6 * Dpi);
            bool l = x < band, r = x >= (int)_outW - band, t = y < band, b = y >= (int)_outH - band;
            return t && l ? 13 : t && r ? 14 : b && l ? 16 : b && r ? 17 : l ? 10 : r ? 11 : t ? 12 : b ? 15 : 0;
        }

        /// <summary>Embedded: the pointer for the spot under it (resize arrows at the edges, else the normal arrow).</summary>
        private void EmbeddedCursor(int x, int y)
        {
            int e = EdgeAt(x, y);
            int id = e is 10 or 11 ? 32644 : e is 12 or 15 ? 32645 : e is 13 or 17 ? 32642 : e is 14 or 16 ? 32643 : 32512;
            SetCursor(LoadCursorW(IntPtr.Zero, (IntPtr)id));
        }

        /// <summary>A press at the window edge: Windows resizes the window from there. True when taken.</summary>
        private bool EdgeClick(int x, int y)
        {
            int e = EdgeAt(x, y);
            if (e == 0) return false;
            ReleaseCapture();
            PostMessageW(Root, 0xA1 /* WM_NCLBUTTONDOWN */, (IntPtr)e, IntPtr.Zero);
            return true;
        }
        /// <summary>The window's caption strip and its buttons, in pixels (scaled with the display, like the window's own buttons).</summary>
        private float Dpi => Math.Max(1f, GetDpiForWindow(_hwnd) / 96f);
        private int BarPx => (int)(40 * Dpi);                       // the window's caption buttons: 46 x 40 at 100 %
        private int BtnPx => (int)(46 * Dpi);
        private static readonly (string cmd, string glyph)[] WinButtons = { ("full", ""), ("min", ""), ("max", ""), ("close", "") };

        /// <summary>Embedded: room at the top for the window's buttons (the menu button, hints and tabs sit below it).</summary>
        private float TopInset => Embedded ? BarPx / (float)Math.Max(1, _outH) : _opt.Sections.Any(s => !s.InWindow) ? 0.06f : 0;   // room for the top bar

        private IntPtr Root => GetAncestor(_hwnd, 2);

        /// <summary>The button under (x, y) in pixels, or -1.</summary>
        private int WinButtonAt(int x, int y)
        {
            if (!Embedded || y < 0 || y >= BarPx) return -1;
            int fromRight = (int)_outW - x;
            if (fromRight <= 0) return -1;
            int k = WinButtons.Length - 1 - fromRight / BtnPx;
            return k >= 0 && k < WinButtons.Length ? k : -1;
        }

        /// <summary>A click in the top strip: a button runs its command, empty space starts moving the window. True when taken.</summary>
        private bool WindowBarClick(int x, int y, bool dbl)
        {
            if (!Embedded || y >= BarPx || _menuOpen) return false;
            int k = WinButtonAt(x, y);
            if (k >= 0) { try { WindowCommand?.Invoke(WinButtons[k].cmd); } catch { } return true; }
            float u = x / (float)_outW, v = y / (float)_outH;
            var b = _menuBtn;
            if (u >= b.x0 && u <= b.x1 && v >= b.y0 && v <= b.y1) return false;
            if (dbl) { try { WindowCommand?.Invoke("max"); } catch { } return true; }
            ReleaseCapture();
            PostMessageW(Root, 0xA1 /* WM_NCLBUTTONDOWN */, (IntPtr)2 /* HTCAPTION */, IntPtr.Zero);   // Windows moves the window
            return true;
        }

        /// <summary>The window's buttons, top right, over the picture (the hovered one lit; close in red).</summary>
        private void DrawWindowBar()
        {
            if (!Embedded) return;
            float bh = BarPx / (float)_outH, bw = BtnPx / (float)_outW, gh = 0.45f * bh;   // glyph about 10 pt, as in the window
            int hover = _inside ? WinButtonAt(_mouseX, _mouseY) : -1;
            bool zoomed = IsZoomed(Root);
            Quad(IntPtr.Zero, 3, 0, 0, 1, bh * 1.6f, 0, 0.45f, 0, 0.02f, 0.025f, 0.035f, 1, g0: 1, g1: 1, g2: 0);   // a soft shade so the buttons read on bright art
            for (int k = 0; k < WinButtons.Length; k++)
            {
                float x0 = 1 - (WinButtons.Length - k) * bw;
                if (k == hover) Quad(IntPtr.Zero, 1, x0, 0, x0 + bw, bh, 0, 1, 0, k == 3 ? 0.77f : 1, k == 3 ? 0.17f : 1, k == 3 ? 0.11f : 1, k == 3 ? 1 : 0.14f);
                string g = WinButtons[k].cmd == "max" && zoomed ? "" : WinButtons[k].glyph;
                var t = TextTex(g, Ts.Icon);
                float gw = gh * t.w / t.h / _A;
                Txt(g, Ts.Icon, x0 + (bw - gw) / 2, (bh - gh) / 2, gh, 0.9f);
            }
        }
    }
}
