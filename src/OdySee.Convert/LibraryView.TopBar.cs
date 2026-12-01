namespace OdySee.Convert
{
    /// <summary>
    /// The top bar: the sections (Home, Movies, Games) as tabs at the top left, on Movies a "3D Player" button, and the settings
    /// gear at the top right (the settings panel). Tab / Shift+Tab and the controller's triggers switch the section; M opens
    /// the settings. Switching asks the host, which swaps the rows in this view (no reload).
    /// </summary>
    public sealed unsafe partial class LibraryView
    {
        private readonly List<(string id, float x0, float y0, float x1, float y1)> _topHits = new();
        private (float x0, float y0, float x1, float y1) _gearRect, _playerRect, _bugRect;

        /// <summary>The "Report a bug" button beside the gear was pressed (the button shows only while someone listens).</summary>
        public event Action ReportBugRequested;

        private List<LibrarySection> SectionTabs => _opt.Sections.Where(s => !s.InWindow).ToList();

        /// <summary>The top bar's line: in the window\x27s title strip (embedded), else a strip at the top.</summary>
        private (float y, float h) TopBarBox => Embedded ? (0f, BarPx / (float)Math.Max(1, _outH)) : (0.012f, 0.05f);

        private void SwitchSection(int d)
        {
            var tabs = SectionTabs;
            if (tabs.Count == 0) return;
            int cur = Math.Max(0, tabs.FindIndex(s => s.Id == _opt.Section));
            var next = tabs[(cur + d + tabs.Count) % tabs.Count];
            RequestSection(next.Id);
        }

        private void RequestSection(string id)
        {
            if (id == _opt.Section && !PageOpen) return;
            ClosePage(); _menuOpen = false;
            if (id == _opt.Section) return;
            try { SectionRequested?.Invoke(id); } catch { }
        }

        /// <summary>Movies' 3D Player: in the window the window's player page, full screen its page here.</summary>
        private void OpenPlayer()
        {
            var s = _opt.Sections.FirstOrDefault(x => x.Id == "PagePlayer");
            if (s == null) return;
            if (Embedded || _opt.LoadPage == null) { try { SectionRequested?.Invoke(s.Id); } catch { } }
            else { _menuOpen = false; OpenPage(s); }
        }

        /// <summary>A click on a tab, the 3D Player button or the gear. True when taken.</summary>
        private bool TopBarClick(int x, int y)
        {
            float u = x / (float)_outW, v = y / (float)_outH;
            foreach (var h in _topHits) if (u >= h.x0 && u <= h.x1 && v >= h.y0 && v <= h.y1) { RequestSection(h.id); return true; }
            var p = _playerRect; if (u >= p.x0 && u <= p.x1 && v >= p.y0 && v <= p.y1) { OpenPlayer(); return true; }
            var g = _gearRect; if (u >= g.x0 && u <= g.x1 && v >= g.y0 && v <= g.y1) { ToggleSettings(); return true; }
            var bg = _bugRect; if (u >= bg.x0 && u <= bg.x1 && v >= bg.y0 && v <= bg.y1) { try { ReportBugRequested?.Invoke(); } catch { } return true; }
            return false;
        }

        private bool Over((float x0, float y0, float x1, float y1) r) =>
            _inside && _mouseX / (float)_outW >= r.x0 && _mouseX / (float)_outW <= r.x1 && _mouseY / (float)_outH >= r.y0 && _mouseY / (float)_outH <= r.y1;

        /// <summary>The app's mark, centred on <paramref name="cy"/>: the screen with two eyes, "OdySee" with "Hub" in cyan, a BETA badge. Returns its width.</summary>
        private float DrawBrand(float x, float cy)
        {
            float px = Dpi / Math.Max(1, _outW), py = Dpi / Math.Max(1, _outH);   // one pixel across / down
            var (ar, ag, ab) = (0f, 0.898f, 0.941f);
            // the screen: a rounded outline 24 × 16 px, a stand, two eyes (the right one fainter)
            float sx = x + 3 * px, sy = cy - 12 * py;
            Quad(IntPtr.Zero, 4, sx, sy, sx + 24 * px, sy + 16 * py, 0, 1, 4 * py, ar, ag, ab, 1, g1: 2 * py);
            Quad(IntPtr.Zero, 1, x + 10 * px, sy + 19 * py, x + 20 * px, sy + 21 * py, 0, 1, py, ar, ag, ab, 1);
            Quad(IntPtr.Zero, 1, x + 9.8f * px, sy + 5.8f * py, x + 14.2f * px, sy + 10.2f * py, 0, 1, 2.2f * py, ar, ag, ab, 1);
            Quad(IntPtr.Zero, 1, x + 15.8f * px, sy + 5.8f * py, x + 20.2f * px, sy + 10.2f * py, 0, 0.55f, 2.2f * py, ar, ag, ab, 1);
            float tx = x + 40 * px, th = 30 * py, ty = cy - th / 2;
            // the text textures carry 8 px of room on the right (Ts.Title: 96 px high): "OdySee" and "Hub" join without a gap
            float trail = th * 10f / 96f / _A;
            tx += Txt("OdySee", Ts.Title, tx, ty, th, 1) - trail;
            tx += Txt("Hub", Ts.Title, tx, ty, th, 1, 0, ar, ag, ab) - trail;
            // BETA: a small outlined badge, fully round ends, the same room on both sides (Ts.Header: 48 px high, 8 px + tracking after the text)
            var bt = TextTex("BETA", Ts.Header); float bh = 9 * py, bw = bh * bt.w / bt.h / _A, ink = bw - bh * 12f / 48f / _A;
            float bx = tx + 6 * px, by = ty + 2 * py, padX = 5 * px, padY = 2.5f * py, b0 = by - padY, b1 = by + bh + padY;
            Quad(IntPtr.Zero, 4, bx - padX, b0, bx + ink + padX, b1, 0, 0.9f, (b1 - b0) / 2, ar, ag, ab, 1, g1: 1.2f * py);
            Txt("BETA", Ts.Header, bx, by, bh, 1, 0, ar, ag, ab);
            return bx + ink + padX - x;
        }

        private void DrawTopBar()
        {
            _topHits.Clear(); _playerRect = default; _gearRect = default; _bugRect = default;
            var tabs = SectionTabs;
            if (tabs.Count == 0) return;
            var (by, bh) = TopBarBox;
            float tb = by + (Embedded ? 24f * Dpi : 24f) / _outH;    // the tabs sit 24 px lower than the window's buttons
            float th = bh * (Embedded ? 0.62f : 0.5f), x = Embedded ? 36f * Dpi / _outW : 0.03f + 12f * Dpi / _outW, ty = tb + (bh - th) / 2;
            x += DrawBrand(x, tb + bh / 2) + 28f * Dpi / _outW;
            foreach (var s in tabs)
            {
                string label = (s.Label ?? s.Id).ToUpperInvariant();
                var t = TextTex(label, Ts.Tab);
                float w = th * t.w / t.h / _A, pad = 0.012f;
                var rect = (x - pad, tb, x + w + pad, tb + bh);
                bool cur = s.Id == _opt.Section, hover = Over(rect);
                Txt(label, Ts.Tab, x, ty, th, cur ? 1 : hover ? 0.9f : 0.55f, cur ? 0.002f : 0);
                if (cur) Quad(IntPtr.Zero, 1, x + w * 0.3f, ty + th + bh * 0.08f, x + w * 0.7f, ty + th + bh * 0.08f + bh * 0.06f, 0.002f, 0.95f, bh * 0.03f, 1, 1, 1, 1);
                _topHits.Add((s.Id, rect.Item1, rect.Item2, rect.Item3, rect.Item4));
                x += w + 0.03f;
            }
            // Movies: the 3D Player (paste a link, open a file)
            if (_opt.Section == "PageLibrary" && _opt.Sections.Any(s => s.Id == "PagePlayer"))
            {
                var t = TextTex("3D Player", Ts.Option);
                float ph = bh * 0.72f, oh = ph * 0.52f, ow = oh * t.w / t.h / _A, gw = oh / _A * 1.4f, pw = ow + gw + 0.03f, py = tb + (bh - ph) / 2;
                var r = (x, py, x + pw, py + ph);
                bool hover = Over(r);
                float ink = Btn(r.x, r.py, r.Item3, r.Item4, ph / 2, hover, 1);   // the convention (LibraryView.Controls.cs)
                Txt("", Ts.Icon, r.x + 0.012f, py + (ph - oh) / 2, oh, 1, 0, ink, ink, ink);
                Txt("3D Player", Ts.Option, r.x + 0.012f + gw, py + (ph - oh) / 2, oh, 1, 0, ink, ink, ink);
                _playerRect = (r.x, r.py, r.Item3, r.Item4);
            }
            // the settings gear, top right (left of the window's buttons when embedded)
            {
                float gh = Embedded ? bh : 0.045f, gw = Embedded ? BtnPx / (float)_outW : gh / _A;
                float gx = Embedded ? 1 - (WinButtons.Length + 1) * BtnPx / (float)_outW : 1 - 0.03f - gw, gy = Embedded ? 0 : tb + (bh - gh) / 2;   // full screen: on the tabs' line
                var r = (gx, gy, gx + gw, gy + gh);
                bool hover = Over(r) || _menuOpen;
                if (Embedded) { if (hover) Quad(IntPtr.Zero, 1, gx, gy, gx + gw, gy + gh, 0, 1, 0, 1, 1, 1, 0.14f); }
                float gink = Embedded ? 1 : Btn(gx, gy, gx + gw, gy + gh, gh / 2, hover, 1);   // full screen: a round button by the convention
                var t = TextTex("", Ts.Icon); float ih = gh * (Embedded ? 0.5f : 0.55f), iw = ih * t.w / t.h / _A;
                Txt("", Ts.Icon, gx + (gw - iw) / 2, gy + (gh - ih) / 2, ih, 1, 0, gink, gink, gink);
                _gearRect = r;
                // "Report a bug" beside the gear (only when the host handles it)
                if (ReportBugRequested != null)
                {
                    float bx = Embedded ? gx - gw : gx - gw - 0.01f;
                    var br = (bx, gy, bx + gw, gy + gh);
                    bool bugHover = Over(br);
                    if (Embedded) { if (bugHover) Quad(IntPtr.Zero, 1, bx, gy, bx + gw, gy + gh, 0, 1, 0, 1, 1, 1, 0.14f); }
                    float bink = Embedded ? 1 : Btn(bx, gy, bx + gw, gy + gh, gh / 2, bugHover, 1);
                    var bt = TextTex("", Ts.Icon); float bih = gh * (Embedded ? 0.5f : 0.55f), biw = bih * bt.w / bt.h / _A;
                    Txt("", Ts.Icon, bx + (gw - biw) / 2, gy + (gh - bih) / 2, bih, 1, 0, bink, bink, bink);
                    _bugRect = br;
                }
            }
        }
    }
}
