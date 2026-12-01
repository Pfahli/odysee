namespace OdySee.Convert
{
    /// <summary>
    /// Settings pages in the look of the in-game panel (Ctrl+Alt+O): the list of settings stays on the left, the page is one dark
    /// card with a cyan edge; inside, small capital headings, rows with the name on the left and the switch, slider or value on
    /// the right, and pill buttons. Choices whose options do not fit as pills show their value as ‹ value › and change in place.
    /// Keys: in the list Up / Down choose a page, Right / Enter go into it; in the page Esc / B (or Left where nothing moves
    /// left) go back to the list, and from the list back to the library.
    /// </summary>
    public sealed unsafe partial class LibraryView
    {
        // the panel's colours (App.xaml: Accent, AccentText, Sub, Muted, Field; GamePanel.xaml's card)
        private static readonly (float r, float g, float b) PAccent = (0f, 0.898f, 0.941f), PAccentText = (0.62f, 0.965f, 0.984f),
            PSub = (0.765f, 0.79f, 0.83f), PMuted = (0.6f, 0.64f, 0.7f), PField = (0.047f, 0.059f, 0.078f), PCard = (0.075f, 0.086f, 0.114f), PSwitchOn = (0f, 0.72f, 0.76f);

        /// <summary>Settings: the focus is in the list on the left (not in the page).</summary>
        private bool _pageNav;
        private readonly List<(int idx, float x0, float y0, float x1, float y1)> _navHits = new();
        private (float x0, float y0, float x1, float y1) _pageClose;

        /// <summary>The open page is a settings page (drawn as list + card).</summary>
        private bool PanelPage => _pageItem == null && _pageId != null && _opt.Sections.Any(s => s.Id == _pageId && (s.IsSetting || s.HasPage));

        /// <summary>The settings list on the left: only on settings pages (the 3D Player's page is a card of its own).</summary>
        private bool PanelNav => _pageId != null && _opt.Sections.Any(s => s.Id == _pageId && s.IsSetting);

        private List<int> SettingIndices() => Enumerable.Range(0, _opt.Sections.Count).Where(i => _opt.Sections[i].IsSetting && _opt.Sections[i].HasPage && !_opt.Sections[i].Hidden).ToList();

        /// <summary>The list entry that stands for the open page (a sub-page marks its parent).</summary>
        private string NavCurrentId
        {
            get
            {
                string id = _pageId;
                for (int k = 0; k < 4 && _opt.Sections.FirstOrDefault(s => s.Id == id) is { Hidden: true, ParentId: string p }; k++) id = p;
                return id;
            }
        }

        private string _lastSetting;

        /// <summary>
        /// The gear: opens the settings straight away (the page last open, else the first) with the focus in the list on the left;
        /// a second click closes them again. Without pages in the view (a host that has none), the menu opens as before.
        /// </summary>
        private void ToggleSettings()
        {
            if (PanelPage) { ClosePage(); return; }
            var idx = SettingIndices();
            if (idx.Count == 0 || _opt.LoadPage == null) { ToggleMenu(); return; }
            _menuOpen = false;
            int pick = idx.FirstOrDefault(i => _opt.Sections[i].Id == _lastSetting, idx[0]);
            OpenPage(_opt.Sections[pick]);
            _pageNav = true;
        }

        /// <summary>Up / Down in the list: the next settings page opens at once (the focus stays in the list).</summary>
        private void NavMove(int d)
        {
            var idx = SettingIndices(); if (idx.Count == 0) return;
            int cur = idx.FindIndex(i => _opt.Sections[i].Id == NavCurrentId);
            int next = Math.Clamp((cur < 0 ? 0 : cur) + d, 0, idx.Count - 1);
            if (next != cur) OpenPage(_opt.Sections[idx[next]]);
        }

        /// <summary>A choice shown as pills when its options are short and few; else as ‹ value › that changes in place.</summary>
        private static bool PillChoice(PageItem it) => it.Kind == PageItemKind.Choice && it.Options.Length <= 4 && it.Options.Sum(o => (o ?? "").Length) <= 34;

        /// <summary>A choice that changes in place (‹ value ›) instead of showing its options side by side.</summary>
        private bool CycleChoice(PageItem it) => it.Options.Length > 5 || (PanelPage && !PillChoice(it));

        /// <summary>In a settings page: does Left move inside the row (a switch, a slider, a choice, a later button)?</summary>
        private bool LeftMovesInRow()
        {
            if (_page == null || _pageRow < 0 || _pageRow >= _page.Items.Count) return false;
            var it = _page.Items[_pageRow];
            return it.Kind switch
            {
                PageItemKind.Link => false,
                PageItemKind.Toggle => it.On,
                PageItemKind.Slider => it.Value > it.Min,
                PageItemKind.Choice => !PillChoice(it) || _pageSub > 0,
                PageItemKind.Buttons => _pageSub > 0,
                _ => false,
            };
        }

        /// <summary>An icon for a row from its name (English or German), so every setting has a sign in front of it.</summary>
        private static string RowIcon(PageItem it)
        {
            if (!string.IsNullOrEmpty(it.Icon)) return it.Icon;
            string s = (it.Label ?? it.Text ?? "").ToLowerInvariant();
            (string[] k, string g)[] map =
            {
                (new[] { "sprache", "language" }, "\uE774"),
                (new[] { "windows" }, "\uE7E8"),
                (new[] { "infobereich", "tray" }, "\uE8A7"),
                (new[] { "update", "version" }, "\uE895"),
                (new[] { "klänge", "klang", "sound" }, "\uE767"),
                (new[] { "helligkeit", "brightness" }, "\uE706"),
                (new[] { "bildmodus", "picture mode" }, "\uE91B"),
                (new[] { "taste", "hotkey", "shortcut", "ctrl+", "strg+" }, "\uE765"),
                (new[] { "ordner", "folder", "nicht festgelegt", "not set", ":\\" }, "\uE8B7"),
                (new[] { "schlüssel", "key", "tmdb", "opensubtitles", "steamgriddb" }, "\uE192"),
                (new[] { "anmeldung", "sign-in", "browser" }, "\uE77B"),
                (new[] { "brille", "glasses", "xreal" }, "\uE954"),
                (new[] { "auge", "eye", "tracking", "vorhersage", "prediction" }, "\uE890"),
                (new[] { "kopf", "head", "umschauen", "look-around" }, "\uE7B5"),
                (new[] { "maus", "cursor", "zeiger" }, "\uE962"),
                (new[] { "tausch", "swap" }, "\uE8AB"),
                (new[] { "vsync" }, "\uE916"),
                (new[] { "tiefe", "depth", "konvergenz", "convergence", "pop-out", "bildebene" }, "\uE81E"),
                (new[] { "modell", "model", "qualität", "quality", "auflösung" }, "\uE950"),
                (new[] { "proxy", "watchdog", "senden", "send" }, "\uE968"),
                (new[] { "diagnose", "diagnostic", "protokoll", "log" }, "\uE9D9"),
                (new[] { "video", "hintergrund", "background", "autoplay" }, "\uE714"),
                (new[] { "spiel", "game", "wiz3d", "geo-11", "reshade", "steam" }, "\uE7FC"),
                (new[] { "film", "movie", "serie" }, "\uE8B2"),
                (new[] { "samsung", "odyssey", "monitor", "display", "bildschirm", "3d" }, "\uE7F4"),
                (new[] { "app" }, "\uE71D"),
                (new[] { "herunterladen", "download" }, "\uE896"),
                (new[] { "einrichtung", "setup" }, "\uE713"),
            };
            foreach (var (k, g) in map) if (k.Any(s.Contains)) return g;
            return "\uE713";
        }

        /// <summary>The icon in front of a row's name; returns how far the name moves right.</summary>
        private float RowIconAt(PageItem it, float x, float y, float h, float fade, float disp, bool focus)
        {
            string g = RowIcon(it); float ih = 0.022f;
            var c = focus ? PAccent : PMuted;
            Txt(g, Ts.Icon, x, y + (h - ih) / 2, ih, fade, disp, c.r, c.g, c.b);
            return 0.032f;
        }

        /// <summary>The library's look (rows, tiles, cross bar, coverflow, showcase): shown with a small sketch of the chosen one.</summary>
        private static bool StyleChoice(PageItem it) => it.Kind == PageItemKind.Choice && it.Options.Length == 5 && it.Options.Any(o => o.Contains("Coverflow", StringComparison.OrdinalIgnoreCase));

        /// <summary>A sketch of a library look in a small frame: what the chosen option will look like.</summary>
        private void StylePreview(int style, float x0, float y0, float w, float h, float a, float disp)
        {
            Quad(IntPtr.Zero, 1, x0, y0, x0 + w, y0 + h, disp, 0.9f * a, 0.008f, PField.r, PField.g, PField.b, 1);
            Quad(IntPtr.Zero, 4, x0, y0, x0 + w, y0 + h, disp, a, 0.008f, PAccent.r, PAccent.g, PAccent.b, 0.35f, g1: 0.0012f);
            void R(float u0, float v0, float u1, float v1, float k = 0.55f) => Quad(IntPtr.Zero, 1, x0 + w * u0, y0 + h * v0, x0 + w * u1, y0 + h * v1, disp, k * a, 0.002f, PAccentText.r, PAccentText.g, PAccentText.b, 1);
            switch (style)
            {
                case 0:   // rows (TV app): a big picture, then rows of posters
                    R(0.06f, 0.08f, 0.94f, 0.42f, 0.35f);
                    for (int r = 0; r < 2; r++) for (int c = 0; c < 6; c++) R(0.06f + c * 0.15f, 0.5f + r * 0.24f, 0.18f + c * 0.15f, 0.68f + r * 0.24f, r == 0 && c == 0 ? 0.95f : 0.5f);
                    break;
                case 1:   // tiles: a grid
                    for (int r = 0; r < 3; r++) for (int c = 0; c < 5; c++) R(0.06f + c * 0.18f, 0.08f + r * 0.29f, 0.2f + c * 0.18f, 0.32f + r * 0.29f, r == 0 && c == 0 ? 0.95f : 0.5f);
                    break;
                case 2:   // cross bar: categories across, titles down
                    for (int c = 0; c < 6; c++) R(0.06f + c * 0.15f, 0.12f, 0.16f + c * 0.15f, 0.3f, c == 1 ? 0.95f : 0.45f);
                    for (int r = 0; r < 3; r++) R(0.21f, 0.38f + r * 0.18f, 0.6f, 0.5f + r * 0.18f, r == 0 ? 0.85f : 0.4f);
                    break;
                case 3:   // coverflow: one in front, the others turned away
                    R(0.38f, 0.12f, 0.62f, 0.88f, 0.95f);
                    for (int c = 0; c < 3; c++) { float d = 0.1f + c * 0.09f; R(0.38f - d - 0.06f, 0.22f, 0.38f - d, 0.78f, 0.4f); R(0.62f + d, 0.22f, 0.62f + d + 0.06f, 0.78f, 0.4f); }
                    break;
                default:   // showcase: one title large with its details
                    R(0.06f, 0.08f, 0.94f, 0.7f, 0.3f);
                    R(0.1f, 0.42f, 0.45f, 0.5f, 0.9f); R(0.1f, 0.55f, 0.3f, 0.62f, 0.6f);
                    for (int c = 0; c < 5; c++) R(0.06f + c * 0.18f, 0.78f, 0.2f + c * 0.18f, 0.94f, 0.45f);
                    break;
            }
        }

        private float PanelRowHeight(PageItem it, float iw) => it.Kind switch
        {
            PageItemKind.Choice when StyleChoice(it) => 0.12f,
            PageItemKind.Header => 0.06f,
            PageItemKind.Note or PageItemKind.Info => TextLines(it.Text) <= 2 ? 0.052f : 0.02f + 0.024f * Math.Min(5, TextLines(it.Text)),
            PageItemKind.Paragraph => Math.Clamp(0.022f + 0.03f * (float)Math.Ceiling((it.Text?.Length ?? 0) / 110.0), 0.055f, 0.14f),
            PageItemKind.Toggle or PageItemKind.Slider or PageItemKind.Choice or PageItemKind.Link => 0.062f,
            PageItemKind.Buttons => 0.012f + PillLines(it, iw) * 0.056f,
            _ => 0.055f,
        };

        /// <summary>About how many lines a text takes in the card (line breaks, about 95 characters a line).</summary>
        private static int TextLines(string s)
        {
            if (string.IsNullOrEmpty(s)) return 1;
            return s.Split('\n').Sum(l => Math.Max(1, (int)Math.Ceiling(l.Length / 95.0)));
        }

        private const float PillH = 0.044f, PillText = 0.022f, PillGap = 0.008f, PillPad = 0.032f;

        private float PillW(string s) { var t = TextTex(s, Ts.Option); return PillText * t.w / t.h / _A + PillPad; }

        /// <summary>How many lines the row's pills take in the width left of / below the label.</summary>
        private int PillLines(PageItem it, float iw)
        {
            float room = string.IsNullOrEmpty(it.Label) ? iw : iw * 0.62f, x = 0; int lines = 1;
            foreach (var o in it.Options)
            {
                float w = Math.Min(PillW(o), room);
                if (x > 0 && x + w > room) { lines++; x = 0; }
                x += w + PillGap;
            }
            return lines;
        }

        /// <summary>A pill in the panel's look: field glass with a fine edge; chosen = soft cyan with a cyan edge; focused = cyan edge.</summary>
        private (float r, float g, float b) Pill(float x0, float y0, float x1, float y1, bool chosen, bool focus, float a, float disp)
        {
            float rad = (y1 - y0) / 2;
            bool hover = _inside && _mouseX / (float)_outW >= x0 && _mouseX / (float)_outW <= x1 && _mouseY / (float)_outH >= y0 && _mouseY / (float)_outH <= y1;
            string key = "pill" + _pageId + (int)(x0 * 4000) + ":" + (int)(y0 * 400);
            float kc = Anim(key + "c", chosen, 16), kf = Anim(key + "f", focus || hover, 18);
            Quad(IntPtr.Zero, 1, x0, y0, x1, y1, disp, 0.92f * a * (1 - kc), rad, PField.r, PField.g, PField.b, 1);
            if (kc > 0.001f) Quad(IntPtr.Zero, 1, x0, y0, x1, y1, disp, 0.16f * a * kc, rad, PAccent.r, PAccent.g, PAccent.b, 1);
            if (kf > 0.001f) Quad(IntPtr.Zero, 1, x0, y0, x1, y1, disp, 0.07f * a * kf, rad, 1, 1, 1, 1);   // a soft glow on hover / focus
            float edge = Math.Max(kc * 0.8f, kf);
            Quad(IntPtr.Zero, 4, x0, y0, x1, y1, disp, a * (1 - edge), rad, 1, 1, 1, 0.14f, g1: 0.0012f);
            if (edge > 0.001f) Quad(IntPtr.Zero, 4, x0, y0, x1, y1, disp, a * edge, rad, PAccent.r, PAccent.g, PAccent.b, 1, g1: 0.0014f + 0.0008f * kf);
            // type: grey → white on hover / focus, cyan when chosen
            float r = PSub.r + (1 - PSub.r) * kf, g = PSub.g + (1 - PSub.g) * kf, b = PSub.b + (1 - PSub.b) * kf;
            return (r + (PAccentText.r - r) * kc, g + (PAccentText.g - g) * kc, b + (PAccentText.b - b) * kc);
        }

        private double _panelOpenT = -10, _panelPageT = -10;
        private bool _panelWasOpen;
        private string _panelLastPage;

        private void DrawPanelPage()
        {
            _pageHits.Clear(); _navHits.Clear();
            double now = _clock.Elapsed.TotalSeconds;
            if (!_panelWasOpen) { _panelOpenT = now; _panelWasOpen = true; }
            if (_panelLastPage != _pageId) { _panelPageT = now; _panelLastPage = _pageId; }
            float open = Ease((float)((now - _panelOpenT) / 0.28)), page = Ease((float)((now - _panelPageT) / 0.22));
            // a neutral, opaque background: no title art and no video behind the settings
            Quad(IntPtr.Zero, 1, -0.01f, 0, 1.01f, 1, 0, 1, 0, 0.043f, 0.05f, 0.067f, 1);
            Quad(IntPtr.Zero, 1, -0.01f, 0, 1.01f, 0.45f, 0, 0.35f, 0, 0.06f, 0.075f, 0.1f, 1);   // a little lighter at the top
            float top = 0.1f + TopInset * 0.5f, bottom = 0.95f;
            bool mouseIn(float a0, float b0, float a1, float b1) => _inside && _mouseX / (float)_outW >= a0 && _mouseX / (float)_outW <= a1 && _mouseY / (float)_outH >= b0 && _mouseY / (float)_outH <= b1;

            // ---- the list of settings on the left
            float nx0 = TabsLeft - (1 - open) * 0.03f, nw = PanelNav ? 0.19f : -0.025f, ny = top + 0.012f;
            if (PanelNav) Txt("Settings", Ts.Header, nx0 + 0.012f, ny, 0.019f, 0.75f * open, 0, PMuted.r, PMuted.g, PMuted.b);
            ny += 0.042f;
            foreach (int si in PanelNav ? SettingIndices() : new List<int>())
            {
                var s = _opt.Sections[si];
                bool cur = s.Id == NavCurrentId, hover = mouseIn(nx0, ny, nx0 + nw, ny + 0.054f);
                float rh = 0.054f;
                float ks = Anim("nav-sel-" + s.Id, cur, 16), kh = Anim("nav-hov-" + s.Id, hover && !cur, 18), kf = Anim("nav-foc-" + s.Id, cur && _pageNav, 16);
                float d = 0.002f * kf + 0.001f * kh, sx = 0.004f * kh;   // hover: a small step to the right
                if (kh > 0.001f) Quad(IntPtr.Zero, 1, nx0, ny, nx0 + nw, ny + rh, d, 0.07f * kh * open, 0.016f, 1, 1, 1, 1);
                if (ks > 0.001f)
                {
                    Quad(IntPtr.Zero, 1, nx0, ny, nx0 + nw, ny + rh, d, 0.14f * ks * open, 0.016f, PAccent.r, PAccent.g, PAccent.b, 1);
                    Quad(IntPtr.Zero, 4, nx0, ny, nx0 + nw, ny + rh, d, (0.55f + 0.45f * kf) * ks * open, 0.016f, PAccent.r, PAccent.g, PAccent.b, 1, g1: 0.0013f + 0.0009f * kf);
                }
                float r = PSub.r + (PAccentText.r - PSub.r) * ks + (1 - PSub.r) * kh, g = PSub.g + (PAccentText.g - PSub.g) * ks + (1 - PSub.g) * kh, b = PSub.b + (PAccentText.b - PSub.b) * ks + (1 - PSub.b) * kh;
                if (!string.IsNullOrEmpty(s.Glyph)) Txt(s.Glyph, Ts.Icon, nx0 + 0.012f + sx, ny + (rh - 0.024f) / 2, 0.024f, open, d, r, g, b);
                Txt(s.Label, Ts.Option, nx0 + 0.04f + sx, ny + (rh - 0.024f) / 2, 0.024f, open, d, r, g, b, nw - 0.05f);
                _navHits.Add((si, nx0, ny, nx0 + nw, ny + rh));
                ny += rh + 0.006f;
            }

            // ---- the page: one card
            float slide = (1 - open) * 0.04f;
            float cx0 = TabsLeft + nw + 0.025f + slide, cx1 = Math.Min(0.975f, cx0 - slide + (PanelNav ? 0.62f : 0.72f)) + slide, cy0 = top + (1 - open) * 0.015f, cy1 = bottom + (1 - open) * 0.015f;
            Quad(IntPtr.Zero, 1, cx0, cy0, cx1, cy1, 0, 0.95f * open, 0.035f, PCard.r, PCard.g, PCard.b, 1);
            Quad(IntPtr.Zero, 4, cx0, cy0, cx1, cy1, 0, open, 0.035f, PAccent.r, PAccent.g, PAccent.b, 0.22f, g1: 0.0014f);
            float px = 0.024f, ix0 = cx0 + px, iw = cx1 - cx0 - 2 * px, hy = cy0 + 0.026f;
            var sec = _opt.Sections.FirstOrDefault(s => s.Id == _pageId);
            if (_page?.Overline is { Length: > 0 } ov) Txt(ov, Ts.Header, ix0, hy, 0.017f, 0.8f, 0, PMuted.r, PMuted.g, PMuted.b, iw - 0.06f);
            Txt(_page?.Title ?? sec?.Label ?? "", Ts.Title, ix0 + (1 - page) * 0.012f, hy + 0.024f, 0.044f, open * (0.3f + 0.7f * page), 0.001f);
            // close (×): back to the library
            float cb = 0.038f, cbw = cb / _A, cbx = cx1 - px - cbw;
            RoundBtn(cbx, hy, cb, "", mouseIn(cbx, hy, cbx + cbw, hy + cb), 1);
            _pageClose = (cbx, hy, cbx + cbw, hy + cb);
            _pageBack = default;
            float helpH = 0.07f;
            float top0 = hy + 0.09f, view = cy1 - 0.025f - helpH - top0;
            if (_page == null) { Txt("Loading …", Ts.Note, ix0, top0, 0.045f, 0.6f); return; }

            var items = _page.Items;
            var heights = items.Select(it => PanelRowHeight(it, iw)).ToArray();
            float total = heights.Sum();
            if (_pageRow >= 0 && !_pageNav && _pageFollow)
            {
                float t0 = heights.Take(_pageRow).Sum(), b0 = t0 + heights[_pageRow];
                if (t0 - _pageScrollTarget < 0.02f) _pageScrollTarget = Math.Max(0, t0 - 0.05f);
                if (b0 - _pageScrollTarget > view - 0.02f) _pageScrollTarget = b0 - view + 0.05f;
            }
            _pageScrollTarget = Math.Clamp(_pageScrollTarget, 0, Math.Max(0, total - view + 0.03f));
            _pageScroll += (_pageScrollTarget - _pageScroll) * 0.25f;
            float y = top0 - _pageScroll;
            for (int i = 0; i < items.Count; i++)
            {
                float h = heights[i];
                // a new page: the rows rise into place one after the other (a few hundredths of a second apart)
                float ri = Ease((float)((now - _panelPageT - Math.Min(i, 10) * 0.025) / 0.22)) * open;
                float ry = y + (1 - ri) * 0.02f, bottom0 = top0 + view;
                if (ry > top0 - 0.03f && ry + h < bottom0 + 0.015f && ri > 0.001f)
                {
                    float fade = Math.Clamp(Math.Min((ry - top0 + 0.03f) / 0.03f, (bottom0 - (ry + h)) / 0.02f + 1), 0, 1) * ri;
                    DrawPanelRow(i, items[i], ix0, ry, iw, h, fade);
                }
                y += h;
            }
            if (total > view)
            {
                float k = view / total, sy = top0 + (_pageScroll / total) * view;
                Quad(IntPtr.Zero, 1, cx1 - 0.009f, sy, cx1 - 0.006f, sy + view * k, 0, 0.3f, 0.0015f, 1, 1, 1, 1);
            }
            // help: what the chosen row does
            {
                int hi = _hoverRow >= 0 && _hoverRow < items.Count && items[_hoverRow].Help != null ? _hoverRow : _pageRow;
                string help = hi >= 0 && hi < items.Count ? items[hi].Help : null;
                float hy0 = cy1 - 0.02f - helpH;
                Quad(IntPtr.Zero, 1, ix0, hy0, ix0 + iw, hy0 + 0.0012f, 0, 0.12f * open, 0, 1, 1, 1, 1);
                float kh = Anim("help" + _pageId + hi, help != null, 12);
                if (help != null) { Txt("\uE946", Ts.Icon, ix0, hy0 + 0.016f, 0.02f, kh * open, 0, PAccent.r, PAccent.g, PAccent.b); Txt(help, Ts.Note, ix0 + 0.028f, hy0 + 0.012f, 0.042f, 0.9f * kh * open, 0, PSub.r, PSub.g, PSub.b); }
            }
        }

        private int _hoverRow = -1;

        private void DrawPanelRow(int i, PageItem it, float x0, float y, float w, float h, float fade)
        {
            if (i == 0) _hoverRow = -1;
            if (_inside && _mouseX / (float)_outW >= x0 - 0.01f && _mouseX / (float)_outW <= x0 + w + 0.01f && _mouseY / (float)_outH >= y && _mouseY / (float)_outH <= y + h && it.Focusable) _hoverRow = i;
            bool focus = i == _pageRow && !_pageNav;
            float pop = focus ? 0.002f : 0, lh = 0.026f;
            bool rowKind = it.Kind is PageItemKind.Toggle or PageItemKind.Slider or PageItemKind.Link || it.Kind == PageItemKind.Choice && !PillChoice(it);
            bool rowHover = rowKind && _inside && _mouseX / (float)_outW >= x0 - 0.01f && _mouseX / (float)_outW <= x0 + w + 0.01f && _mouseY / (float)_outH >= y && _mouseY / (float)_outH <= y + h;
            float kr = Anim("row" + _pageId + i, rowKind && focus, 18), kv = Anim("rowh" + _pageId + i, rowHover && !focus, 18);
            if (kr + kv > 0.001f)
            {
                Quad(IntPtr.Zero, 1, x0 - 0.01f, y + 0.003f, x0 + w + 0.01f, y + h - 0.003f, 0, (0.05f * kr + 0.035f * kv) * fade, 0.014f, 1, 1, 1, 1);
                if (kr > 0.001f) Quad(IntPtr.Zero, 4, x0 - 0.01f, y + 0.003f, x0 + w + 0.01f, y + h - 0.003f, 0, 0.7f * kr * fade, 0.014f, PAccent.r, PAccent.g, PAccent.b, 1, g1: 0.0016f);
            }
            float ly = y + (h - lh) / 2;
            switch (it.Kind)
            {
                case PageItemKind.Header:
                {
                    float hx = x0;
                    if (!string.IsNullOrEmpty(it.Icon)) { Txt(it.Icon, Ts.Icon, x0, y + h - 0.03f, 0.022f, 0.9f * fade, 0, PAccent.r, PAccent.g, PAccent.b); hx += 0.03f; }
                    Txt(it.Label, Ts.Header, hx, y + h - 0.026f, 0.018f, 0.85f * fade, 0, PMuted.r, PMuted.g, PMuted.b, w);
                    break;
                }
                case PageItemKind.Paragraph:
                    Txt(it.Text, Ts.Para, x0, y + 0.006f, 0.12f, 0.85f * fade, 0, PSub.r, PSub.g, PSub.b);
                    break;
                case PageItemKind.Note:
                case PageItemKind.Info:
                {
                    var c = it.Kind == PageItemKind.Note ? PMuted : PSub; float a = it.Kind == PageItemKind.Note ? 0.8f : 0.95f;
                    // up to two lines: the note style; longer: the paragraph style (up to five lines), its height from the row
                    if (TextLines(it.Text) <= 2) Txt(it.Text, Ts.Note, x0, y + 0.006f, 0.04f, a * fade, 0, c.r, c.g, c.b, w);
                    else Txt(it.Text, Ts.Para, x0, y + 0.006f, 0.12f, a * fade, 0, c.r, c.g, c.b, w);   // the texture holds five lines; shorter texts leave its lower part empty
                    break;
                }
                case PageItemKind.Toggle:
                {
                    float sh = 0.034f, sw = sh * 1.8f / _A, sx = x0 + w - sw, sy = y + (h - sh) / 2;
                    float ix = RowIconAt(it, x0, y, h, fade, pop, focus);
                    Txt(it.Label, Ts.Option, x0 + ix, ly, lh, fade, pop, focus ? 1 : PSub.r, focus ? 1 : PSub.g, focus ? 1 : PSub.b, w - sw - 0.02f);
                    float on = Anim("tog" + _pageId + i, it.On, 16);
                    Quad(IntPtr.Zero, 1, sx, sy, sx + sw, sy + sh, pop, 0.95f * fade, sh / 2, 0.165f + (PSwitchOn.r - 0.165f) * on, 0.19f + (PSwitchOn.g - 0.19f) * on, 0.23f + (PSwitchOn.b - 0.23f) * on, 1);
                    float kd = sh * 0.78f, kx = sx + (sh - kd) / 2 / _A + (sw - sh / _A) * on;
                    Quad(IntPtr.Zero, 1, kx, sy + (sh - kd) / 2, kx + kd / _A, sy + (sh + kd) / 2, pop, fade, kd / 2, 0.91f, 0.92f, 0.94f, 1);
                    _pageHits.Add((i, 0, x0, y, x0 + w, y + h));
                    break;
                }
                case PageItemKind.Slider:
                {
                    float lw = Math.Min(w * 0.36f, 0.2f) + 0.032f, vw = 0.085f;
                    float ix = RowIconAt(it, x0, y, h, fade, pop, focus);
                    Txt(it.Label, Ts.Option, x0 + ix, ly, lh, fade, pop, focus ? 1 : PSub.r, focus ? 1 : PSub.g, focus ? 1 : PSub.b, lw - 0.01f);
                    string vt = it.ValueText ?? FormatValue(it);
                    var vtex = TextTex(vt, Ts.Value); float vh = 0.024f, vtw = Math.Min(vh * vtex.w / vtex.h / _A, vw);
                    Txt(vt, Ts.Value, x0 + w - vtw, y + (h - vh) / 2, vh, fade, pop, 1, 1, 1, vw);
                    float tx0 = x0 + lw, tx1 = x0 + w - vw - 0.012f, bh = 0.006f, by = y + (h - bh) / 2;
                    float k = (float)Math.Clamp((it.Value - it.Min) / Math.Max(1e-9, it.Max - it.Min), 0, 1);
                    Quad(IntPtr.Zero, 1, tx0, by, tx1, by + bh, 0, 0.2f * fade, bh / 2, 1, 1, 1, 1);
                    Quad(IntPtr.Zero, 1, tx0, by, tx0 + (tx1 - tx0) * k, by + bh, pop, fade, bh / 2, PAccent.r, PAccent.g, PAccent.b, 1);
                    float kd = focus ? 0.026f : 0.021f, kx = tx0 + (tx1 - tx0) * k - kd / 2 / _A;
                    Quad(IntPtr.Zero, 1, kx, by + bh / 2 - kd / 2, kx + kd / _A, by + bh / 2 + kd / 2, pop, fade, kd / 2, 1, 1, 1, 1);
                    _pageHits.Add((i, 0, tx0, y, tx1, y + h));
                    break;
                }
                case PageItemKind.Choice when !PillChoice(it):
                {
                    // the value as one pill on the right: ‹ value ›; left / right / a click change it
                    string val = it.Selected >= 0 && it.Selected < it.Options.Length ? it.Options[it.Selected] : "—";
                    string vtx = "‹  " + Tr(val) + "  ›";
                    float pw = Math.Min(PillW(vtx), w * 0.6f), pxr = x0 + w - pw, py = y + (h - PillH) / 2;
                    float ix = RowIconAt(it, x0, y, h, fade, pop, focus);
                    float prevW = 0;
                    if (StyleChoice(it))   // a sketch of the chosen look, left of the value
                    {
                        float ph = h - 0.024f; prevW = ph * 1.6f / _A;
                        StylePreview(it.Selected, pxr - prevW - 0.014f, y + 0.012f, prevW, ph, fade, pop);
                        prevW += 0.014f;
                    }
                    Txt(it.Label, Ts.Option, x0 + ix, ly, lh, fade, pop, focus ? 1 : PSub.r, focus ? 1 : PSub.g, focus ? 1 : PSub.b, w - pw - 0.02f - ix - prevW);
                    var ink = Pill(pxr, py, x0 + w, py + PillH, false, focus, fade, pop);
                    Txt(vtx, Ts.Option, pxr + PillPad / 2, py + (PillH - PillText) / 2, PillText, fade, pop, ink.r, ink.g, ink.b, pw - PillPad);
                    _pageHits.Add((i, 0, pxr, py, x0 + w, py + PillH));
                    break;
                }
                case PageItemKind.Link:
                {
                    float ix = RowIconAt(it, x0, y, h, fade, pop, focus);
                    float cw = 0.02f; string val = it.ValueText ?? "";
                    var vt = TextTex(val, Ts.Option); float vh = 0.023f, vw = string.IsNullOrEmpty(val) ? 0 : Math.Min(vh * vt.w / vt.h / _A, w * 0.5f);
                    float kh = Anim("lnk" + _pageId + i, focus, 18);
                    Txt("\uE76C", Ts.Icon, x0 + w - cw + 0.004f * kh, y + (h - 0.02f) / 2, 0.02f, fade, pop, PMuted.r + (PAccent.r - PMuted.r) * kh, PMuted.g + (PAccent.g - PMuted.g) * kh, PMuted.b + (PAccent.b - PMuted.b) * kh);
                    if (vw > 0) Txt(val, Ts.Option, x0 + w - cw - 0.01f - vw, y + (h - vh) / 2, vh, fade, pop, PMuted.r, PMuted.g, PMuted.b, w * 0.5f);
                    Txt(it.Label, Ts.Option, x0 + ix, ly, lh, fade, pop, focus ? 1 : PSub.r, focus ? 1 : PSub.g, focus ? 1 : PSub.b, w - ix - vw - cw - 0.03f);
                    _pageHits.Add((i, 0, x0, y, x0 + w, y + h));
                    break;
                }
                case PageItemKind.Buttons when it.Glyphs != null:
                    DrawRow(i, it, x0, y, w, h, fade);   // tiles (a title's page): their own look
                    break;
                case PageItemKind.Choice:
                case PageItemKind.Buttons:
                {
                    bool choice = it.Kind == PageItemKind.Choice, labelled = !string.IsNullOrEmpty(it.Label);
                    float room = labelled ? w * 0.62f : w, rx0 = labelled ? x0 + w - room : x0;
                    if (labelled) { float ix = RowIconAt(it, x0, y + 0.006f, PillH, fade, 0, focus); Txt(it.Label, Ts.Option, x0 + ix, y + 0.006f + (PillH + 0.006f - lh) / 2, lh, fade, 0, PSub.r, PSub.g, PSub.b, w - room - 0.015f - ix); }
                    // lay the pills out in lines (right-aligned next to a label)
                    var lines = new List<List<(int k, float pw)>> { new() };
                    float lx = 0;
                    for (int k = 0; k < it.Options.Length; k++)
                    {
                        float pw = Math.Min(PillW(it.Options[k]), room);
                        if (lx > 0 && lx + pw > room) { lines.Add(new()); lx = 0; }
                        lines[^1].Add((k, pw)); lx += pw + PillGap;
                    }
                    float py = y + 0.006f;
                    foreach (var line in lines)
                    {
                        float lineW = line.Sum(p => p.pw) + PillGap * (line.Count - 1);
                        float x = labelled ? x0 + w - lineW : rx0;
                        foreach (var (k, pw) in line)
                        {
                            bool sel = choice && k == it.Selected, here = focus && k == _pageSub;
                            float d = here ? 0.002f : 0;
                            var ink = Pill(x, py, x + pw, py + PillH, sel, here, fade, d);
                            Txt(it.Options[k], Ts.Option, x + PillPad / 2, py + (PillH - PillText) / 2, PillText, fade, d, ink.r, ink.g, ink.b, pw - PillPad);
                            _pageHits.Add((i, k, x, py, x + pw, py + PillH));
                            x += pw + PillGap;
                        }
                        py += 0.056f;
                    }
                    break;
                }
                default:
                    DrawRow(i, it, x0, y, w, h, fade);
                    break;
            }
        }
    }
}
