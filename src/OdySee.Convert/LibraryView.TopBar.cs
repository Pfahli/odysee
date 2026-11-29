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
            var g = _gearRect; if (u >= g.x0 && u <= g.x1 && v >= g.y0 && v <= g.y1) { ToggleMenu(); return true; }
            var bg = _bugRect; if (u >= bg.x0 && u <= bg.x1 && v >= bg.y0 && v <= bg.y1) { try { ReportBugRequested?.Invoke(); } catch { } return true; }
            return false;
        }

        private bool Over((float x0, float y0, float x1, float y1) r) =>
            _inside && _mouseX / (float)_outW >= r.x0 && _mouseX / (float)_outW <= r.x1 && _mouseY / (float)_outH >= r.y0 && _mouseY / (float)_outH <= r.y1;

        private void DrawTopBar()
        {
            _topHits.Clear(); _playerRect = default; _gearRect = default; _bugRect = default;
            var tabs = SectionTabs;
            if (tabs.Count == 0) return;
            var (by, bh) = TopBarBox;
            float tb = by + (Embedded ? 12f * Dpi : 12f) / _outH;    // the tabs sit 12 px lower than the window's buttons
            float th = bh * (Embedded ? 0.62f : 0.5f), x = Embedded ? 24f * Dpi / _outW : 0.03f, ty = tb + (bh - th) / 2;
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
                Quad(IntPtr.Zero, 1, r.x, r.py, r.Item3, r.Item4, 0.001f, hover ? 1 : 0.85f, ph / 2, hover ? 0.2f : 1, hover ? 0.62f : 1, hover ? 1 : 1, hover ? 1 : 0.14f);
                Quad(IntPtr.Zero, 4, r.x, r.py, r.Item3, r.Item4, 0.001f, 0.6f, ph / 2, 1, 1, 1, 0.3f, g1: 0.0015f);
                Txt("", Ts.Icon, r.x + 0.012f, py + (ph - oh) / 2, oh, 1, 0.001f);
                Txt("3D Player", Ts.Option, r.x + 0.012f + gw, py + (ph - oh) / 2, oh, 1, 0.001f);
                _playerRect = (r.x, r.py, r.Item3, r.Item4);
            }
            // the settings gear, top right (left of the window's buttons when embedded)
            {
                float gh = Embedded ? bh : 0.045f, gw = Embedded ? BtnPx / (float)_outW : gh / _A;
                float gx = Embedded ? 1 - (WinButtons.Length + 1) * BtnPx / (float)_outW : 1 - 0.03f - gw, gy = Embedded ? 0 : tb + (bh - gh) / 2;   // full screen: on the tabs' line
                var r = (gx, gy, gx + gw, gy + gh);
                bool hover = Over(r) || _menuOpen;
                if (Embedded) { if (hover) Quad(IntPtr.Zero, 1, gx, gy, gx + gw, gy + gh, 0, 1, 0, 1, 1, 1, 0.14f); }
                else Glass(gx, gy, gx + gw, gy + gh, gh / 2);
                if (!Embedded) Quad(IntPtr.Zero, 1, gx, gy, gx + gw, gy + gh, 0.001f, hover ? 1 : 0.5f, gh / 2, hover ? 0.2f : 0.1f, hover ? 0.62f : 0.11f, hover ? 1 : 0.14f, 1);
                var t = TextTex("", Ts.Icon); float ih = gh * (Embedded ? 0.5f : 0.55f), iw = ih * t.w / t.h / _A;
                Txt("", Ts.Icon, gx + (gw - iw) / 2, gy + (gh - ih) / 2, ih, 1);
                _gearRect = r;
                // "Report a bug" beside the gear (only when the host handles it)
                if (ReportBugRequested != null)
                {
                    float bx = Embedded ? gx - gw : gx - gw - 0.01f;
                    var br = (bx, gy, bx + gw, gy + gh);
                    bool bugHover = Over(br);
                    if (Embedded) { if (bugHover) Quad(IntPtr.Zero, 1, bx, gy, bx + gw, gy + gh, 0, 1, 0, 1, 1, 1, 0.14f); }
                    else Glass(bx, gy, bx + gw, gy + gh, gh / 2);
                    if (!Embedded) Quad(IntPtr.Zero, 1, bx, gy, bx + gw, gy + gh, 0.001f, bugHover ? 1 : 0.5f, gh / 2, bugHover ? 0.2f : 0.1f, bugHover ? 0.62f : 0.11f, bugHover ? 1 : 0.14f, 1);
                    var bt = TextTex("\uEBE8", Ts.Icon); float bih = gh * (Embedded ? 0.5f : 0.55f), biw = bih * bt.w / bt.h / _A;
                    Txt("\uEBE8", Ts.Icon, bx + (gw - biw) / 2, gy + (gh - bih) / 2, bih, 1);
                    _bugRect = br;
                }
            }
        }
    }
}
