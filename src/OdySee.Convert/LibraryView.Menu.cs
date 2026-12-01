using OdySee.Convert.Native;

namespace OdySee.Convert
{
    /// <summary>A section of the app, as in the window's sidebar; <see cref="InWindow"/>: opening it leaves the 3D view for the window.</summary>
    public sealed class LibrarySection { public string Id, Label, Glyph; public bool InWindow; /** <summary>The page can be shown inside the 3D view.</summary> */ public bool HasPage; /** <summary>A settings page: listed behind the menu's one "Settings" entry (as in the window).</summary> */ public bool IsSetting; /** <summary>A sub-page: not listed in the menu or the settings list; opened from its parent page (<see cref="ParentId"/> stays marked).</summary> */ public bool Hidden; public string ParentId; }

    /// <summary>
    /// The sections menu (top left, ≡): the same sections as the window's sidebar. The 3D views (Home, Movies, Games) switch in
    /// place; the others close the 3D view and open the page in the window. M / controller Menu / a click opens it.
    /// </summary>
    public sealed unsafe partial class LibraryView
    {
        private const int MenuRowH = 72, MenuTexW = 720;
        private bool _menuOpen;
        private int _menuSel;
        private float _menuAnim;
        private IntPtr _menuSrv;
        private (float x0, float y0, float x1, float y1) _menuBtn;
        private readonly List<(int idx, float x0, float y0, float x1, float y1)> _menuHits = new();

        private const float MenuBtnH = 0.05f, MenuBtnY = 0.042f;
        /// <summary>Where tabs may start (right of the menu button).</summary>
        private float TabsLeft => Margin;                            // the sections sit in the top bar; the gear (top right) opens the settings
        /// <summary>The menu button: in the window's title strip at the left edge (embedded), else near the top left corner.</summary>
        private float MenuBtnX => Embedded ? 24f * Dpi / Math.Max(1, _outW) : 0.022f;
        private (float y, float h) MenuBtnBox => Embedded ? (24f * Dpi / Math.Max(1, _outH), 30f * Dpi / Math.Max(1, _outH)) : (0.026f, MenuBtnH);   // 24 px from the top, as from the left

        private bool _menuSettings;
        /// <summary>The rows the menu shows: the apps and one "Settings" entry, or "Back" and the settings (n = Settings, n + 1 = Back).</summary>
        private List<int> MenuRows()
        {
            int n = _opt.Sections.Count;
            var rows = new List<int>();
            if (!_opt.Sections.Any(x => x.IsSetting)) { for (int i = 0; i < n; i++) if (!_opt.Sections[i].Hidden) rows.Add(i); return rows; }
            if (SectionTabs.Count > 0) { for (int i = 0; i < n; i++) if (_opt.Sections[i].IsSetting && !_opt.Sections[i].Hidden) rows.Add(i); return rows; }   // the sections are tabs: the panel is the settings
            if (_menuSettings) { rows.Add(n + 1); for (int i = 0; i < n; i++) if (_opt.Sections[i].IsSetting && !_opt.Sections[i].Hidden) rows.Add(i); }
            else { for (int i = 0; i < n; i++) if (!_opt.Sections[i].IsSetting && !_opt.Sections[i].Hidden) rows.Add(i); rows.Add(n); }
            return rows;
        }

        private void ToggleMenu()
        {
            if (_opt.Sections.Count == 0) return;
            _menuOpen = !_menuOpen;
            if (!_menuOpen) return;
            int cur = _opt.Sections.FindIndex(s => s.Id == (PageOpen ? _pageId : _opt.Section));
            _menuSettings = cur >= 0 && _opt.Sections[cur].IsSetting;   // open where the current page is
            _menuSel = Math.Max(0, MenuRows().IndexOf(cur));
        }

        /// <summary>Opens the menu (the host or a test; the user opens it with M / Menu / a click).</summary>
        public void OpenMenu() { if (!_menuOpen) ToggleMenu(); }
        /// <summary>Shows the controller buttons (true) or the keyboard keys (false) in the hint until the next input.</summary>
        public bool ControllerHints { get => _padMode; set { _padMode = value; _inputSeen = true; } }

        private void MenuMove(int d) { int c = MenuRows().Count; _menuSel = (_menuSel + d + c) % c; }

        /// <summary>A row was chosen (its position): "Settings" and "Back" switch the list, a section opens.</summary>
        private void PickRow(int pos)
        {
            var rows = MenuRows();
            if (pos < 0 || pos >= rows.Count) return;
            int i = rows[pos], n = _opt.Sections.Count;
            if (i == n) { _menuSettings = true; _menuSel = 1; return; }
            if (i == n + 1) { _menuSettings = false; _menuSel = MenuRows().IndexOf(n); return; }
            PickSection(i);
        }

        private void PickSection(int i)
        {
            _menuOpen = false;
            if (i < 0 || i >= _opt.Sections.Count) return;
            var s = _opt.Sections[i];
            if (s.InWindow && s.HasPage && _opt.LoadPage != null) { _pageNav = false; OpenPage(s); return; }   // settings pages open inside the view
            if (s.Id == _opt.Section) { ClosePage(); return; }
            ClosePage();
            try { SectionRequested?.Invoke(s.Id); } catch { }
        }

        /// <summary>Keys while the menu is open; true when the key was used.</summary>
        private bool MenuKey(int vk)
        {
            if (!_menuOpen) { if (vk == 0x4D) { ToggleMenu(); return true; } return false; }   // M opens it
            switch (vk)
            {
                case 0x26: MenuMove(-1); break;
                case 0x28: MenuMove(1); break;
                case 0x0D: case 0x20: case 0x27: PickRow(_menuSel); break;
                case 0x25: case 0x08: if (_menuSettings) { _menuSettings = false; _menuSel = MenuRows().IndexOf(_opt.Sections.Count); } else _menuOpen = false; break;
                case 0x1B: case 0x4D: _menuOpen = false; break;
            }
            return true;                                              // the view underneath does not move while the menu is open
        }

        /// <summary>Controller while the menu is open; true when the action was used.</summary>
        private bool MenuPad(Gamepad.Action a)
        {
            if (!_menuOpen) { if (a == Gamepad.Action.OpenMenu) { ToggleMenu(); return true; } return false; }
            switch (a)
            {
                case Gamepad.Action.Up: MenuMove(-1); break;
                case Gamepad.Action.Down: MenuMove(1); break;
                case Gamepad.Action.Accept: case Gamepad.Action.Right: PickRow(_menuSel); break;
                case Gamepad.Action.Back: case Gamepad.Action.Left: if (_menuSettings) { _menuSettings = false; _menuSel = MenuRows().IndexOf(_opt.Sections.Count); } else _menuOpen = false; break;
                case Gamepad.Action.OpenMenu: _menuOpen = false; break;
            }
            return true;
        }

        /// <summary>A click: the button toggles, a row opens its section, anywhere else closes. True when the menu took it.</summary>
        private bool MenuClick(int x, int y)
        {
            float u = x / (float)_outW, v = y / (float)_outH;
            var b = _menuBtn;
            if (_opt.Sections.Count > 0 && u >= b.x0 && u <= b.x1 && v >= b.y0 && v <= b.y1) { ToggleMenu(); return true; }
            if (!_menuOpen) return false;
            foreach (var h in _menuHits) if (u >= h.x0 && u <= h.x1 && v >= h.y0 && v <= h.y1) { PickRow(h.idx); return true; }
            _menuOpen = false;
            return true;
        }

        private void MenuHover(int x, int y)
        {
            if (!_menuOpen) return;
            float u = x / (float)_outW, v = y / (float)_outH;
            foreach (var h in _menuHits) if (u >= h.x0 && u <= h.x1 && v >= h.y0 && v <= h.y1) _menuSel = h.idx;
        }

        /// <summary>Every controller action: the hint switches to controller buttons; the open menu takes the action.</summary>
        private bool PadFirst(Gamepad.Action a) { _padMode = true; _inputSeen = true; return MenuPad(a) || PagePad(a); }
        private bool _inputSeen;

        private void UpdateMenu(float dt)
        {
            if (!_inputSeen && _pad.Connected) _padMode = true;      // a controller is connected and nothing was pressed yet: show its buttons
            _menuAnim = Approach(_menuAnim, _menuOpen ? 1 : 0, 14, dt);
        }

        /// <summary>One row per section: its icon (the window's glyph), the name, and an arrow for sections that open in the window.</summary>
        private void BuildMenu()
        {
            int n = _opt.Sections.Count;
            if (n == 0) return;
            var cov = Gdi.Render(MenuTexW, MenuRowH * (n + 2), dc =>
            {
                var ic = Gdi.Font(38, 400, "Segoe Fluent Icons"); var ic2 = Gdi.Font(26, 400, "Segoe Fluent Icons"); var f = Gdi.Font(40, 500, Gdi.Body);
                for (int i = 0; i < n; i++)
                {
                    var s = _opt.Sections[i]; int y = i * MenuRowH;
                    if (!string.IsNullOrEmpty(s.Glyph)) { Gdi.Select(dc, ic); Gdi.Text(dc, s.Glyph, 18, y, 60, MenuRowH, 0x1 | 0x4 | 0x20); }
                    Gdi.Select(dc, f); Gdi.Text(dc, Tr(s.Label ?? s.Id), 100, y, MenuTexW - 180, MenuRowH, 0x4 | 0x20 | 0x8000);
                    if (s.InWindow && !s.HasPage) { Gdi.Select(dc, ic2); Gdi.Text(dc, "", MenuTexW - 70, y, 50, MenuRowH, 0x1 | 0x4 | 0x20); }
                }
                foreach (var (k, glyph, label) in new[] { (n, "\uE713", "Settings"), (n + 1, "\uE72B", "Back") })
                {
                    Gdi.Select(dc, ic); Gdi.Text(dc, glyph, 18, k * MenuRowH, 60, MenuRowH, 0x1 | 0x4 | 0x20);
                    Gdi.Select(dc, f); Gdi.Text(dc, Tr(label), 100, k * MenuRowH, MenuTexW - 180, MenuRowH, 0x4 | 0x20);
                }
                Gdi.Delete(ic); Gdi.Delete(ic2); Gdi.Delete(f);
            });
            D3D.Release(_menuSrv);
            _menuSrv = Srv(MenuTexW, (uint)(MenuRowH * (n + 2)), cov, out _);   // coverage (drawn as text: kind 2)
        }

        private void ReleaseMenu() { D3D.Release(_menuSrv); _menuSrv = IntPtr.Zero; }

        /// <summary>The ≡ button (always) and the menu panel (while open or closing), on top of everything.</summary>
        /// <summary>
        /// The app's logo (a rounded screen with two eyes, drawn so it stays sharp at any size), "OdySeeHub" as one word and a small
        /// BETA badge raised beside "Hub".
        /// </summary>
        private void DrawBrand(float x, float y, float h, float alpha)
        {
            const float cr = 0.13f, cg = 0.83f, cb = 0.93f;                  // the logo's cyan (the window menu's logo, on a 30 × 30 grid)
            float lw = h / _A, k = h / 30f, ku = lw / 30f;
            Quad(IntPtr.Zero, 4, x + 3 * ku, y + 6 * k, x + 27 * ku, y + 22 * k, 0, alpha, 4 * k, cr, cg, cb, 1, g1: 2 * k);   // the screen
            Quad(IntPtr.Zero, 1, x + 9 * ku, y + 25 * k, x + 21 * ku, y + 27 * k, 0, alpha, k, cr, cg, cb, 1);                // its stand
            float es = 4.4f * k;
            Quad(IntPtr.Zero, 1, x + 9.8f * ku, y + 11.8f * k, x + 9.8f * ku + es / _A, y + 11.8f * k + es, 0, alpha, es / 2, cr, cg, cb, 1);          // the eyes
            Quad(IntPtr.Zero, 1, x + 15.8f * ku, y + 11.8f * k, x + 15.8f * ku + es / _A, y + 11.8f * k + es, 0, alpha * 0.55f, es / 2, cr, cg, cb, 1);
            float tx = x + lw + h * 0.28f / _A;
            // "OdySeeHub" as one word in two colours: each text block ends in 8 px of padding (1/12 of its height), taken back here
            tx += Txt("OdySee", Ts.Title, tx, y, h, alpha) - h * 0.13f / _A;
            tx += Txt("Hub", Ts.Title, tx, y, h, alpha, 0, 0f, 0.9f, 0.94f) - h * 0.04f / _A;
            // a small BETA badge raised to the top of "Hub", like a superscript
            float bh = h * 0.36f, by = y + h * 0.06f, th = bh * 0.72f;
            var t = TextTex("Beta", Ts.Header);
            float tw = th * t.w / t.h / _A, bw = tw + bh * 0.7f / _A;
            Quad(IntPtr.Zero, 4, tx, by, tx + bw, by + bh, 0, alpha, bh / 2, cr, cg, cb, 0.9f, g1: bh * 0.07f);
            Txt("Beta", Ts.Header, tx + (bw - tw) / 2, by + (bh - th) / 2, th, alpha, 0, cr, cg, cb);
        }

        private void DrawMenu()
        {
            int n = _opt.Sections.Count;
            if (n == 0) return;
            if (_menuSrv == IntPtr.Zero) BuildMenu();
            float open = _menuAnim;
            _menuBtn = default;                                      // no menu button: the gear in the top bar opens the settings

            _menuHits.Clear();
            if (open < 0.01f) return;
            // the window's menu: a full-height panel from the left over a dimmed screen, the name on top, APPS and SETTINGS,
            // the current section as a cyan pill with dark text (the window's NavItem), the keyboard / controller choice lighter
            Quad(IntPtr.Zero, 1, -0.01f, 0, 1.01f, 1, 0, 0.6f * open, 0, 0, 0, 0, 1);
            float rh = 0.05f, th = rh * 0.6f, tw = th * MenuTexW / MenuRowH / _A, padX = 0.014f;
            float pw = Math.Max(0.235f, tw + 2 * padX + 0.01f), px0 = -(1 - open) * pw;
            Quad(IntPtr.Zero, 1, px0, -0.01f, px0 + pw, 1.01f, 0, open, 0, 0.063f, 0.075f, 0.094f, 1);
            Quad(IntPtr.Zero, 1, px0 + pw - 0.0008f, 0, px0 + pw, 1, 0, 0.12f * open, 0, 1, 1, 1, 1);
            float lx = px0 + padX + 0.004f;
            DrawBrand(lx, 0.045f, 0.042f, open);
            var rows = MenuRows();
            float y = 0.125f;
            Txt(_menuSettings || SectionTabs.Count > 0 ? "Settings" : "Apps", Ts.Header, lx, y, 0.02f, 0.75f * open, 0, 0.6f, 0.64f, 0.7f);
            y += 0.032f;
            for (int pos = 0; pos < rows.Count; pos++)
            {
                int i = rows[pos];
                var s = i < n ? _opt.Sections[i] : null;
                bool sel = pos == _menuSel, cur = s != null && (PageOpen ? s.Id == _pageId : s.Id == _opt.Section);
                float x0 = px0 + padX, x1 = px0 + pw - padX;
                // the convention (LibraryView.Controls.cs): the focused row white with dark type; the page on show a dark glass button
                float c = 1;
                if (sel) c = Btn(x0, y, x1, y + rh, 0.014f, true, open, ring: cur, disp: 0.001f);
                else if (cur) Btn(x0, y, x1, y + rh, 0.014f, false, open);
                float ty = y + (rh - th) / 2;
                Quad(_menuSrv, 2, x0 + 0.004f, ty, x0 + 0.004f + tw, ty + th, sel ? 0.001f : 0, (sel || cur ? 1 : 0.85f) * open, 0, c, c, c, 1, 0, i / (float)(n + 2), 1, (i + 1) / (float)(n + 2));
                _menuHits.Add((pos, x0, y, x1, y + rh));
                y += rh + 0.004f;
            }
        }
    }
}
