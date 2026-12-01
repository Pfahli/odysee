using OdySee.Convert.Native;

namespace OdySee.Convert
{
    public enum PageItemKind { Header, Note, Info, Paragraph, Choice, Toggle, Slider, Buttons, Images, Hero, Link }

    /// <summary>One row of a settings page in the 3D view. <see cref="Id"/> is the host's handle for the control behind it.</summary>
    public sealed class PageItem
    {
        public PageItemKind Kind;
        public string Label, Text, ValueText;
        public string[] Options = Array.Empty<string>();
        /// <summary>Buttons with icons (Segoe Fluent Icons, one per option) are drawn as tiles: the icon above the label.</summary>
        public string[] Glyphs;
        /// <summary>An icon (Segoe Fluent Icons) in front of the row's name or a heading; null: one is picked from the name.</summary>
        public string Icon;
        /// <summary>One or two sentences on what the row does, shown at the bottom of a settings page while the row is chosen.</summary>
        public string Help;
        public int Selected = -1, Id;
        public bool On;
        public double Value, Min, Max = 1, Step;
        /// <summary>Images: one picture per option (<see cref="Options"/> are the captions), loaded on a worker thread when it comes into view;
        /// <see cref="ImageKeys"/> name them for the cache, <see cref="ImageAspect"/> is the tiles' width / height.</summary>
        public string[] ImageKeys = Array.Empty<string>();
        public Func<int, (byte[] bgra, int w, int h)?> LoadImage;
        public float ImageAspect = 2f / 3;
        /// <summary>Hero (a film's page head, see LibraryView.Hero.cs): small badges under the info line (3D, 1080p, TMDB 7.2, CC …).</summary>
        public string[] Chips;
        /// <summary>Hero: the line under the progress bar ("1 h 8 min left"); <see cref="Value"/> is the watched share 0..1.</summary>
        public string Caption;
        internal bool Focusable => Kind is PageItemKind.Choice or PageItemKind.Toggle or PageItemKind.Slider or PageItemKind.Buttons or PageItemKind.Images or PageItemKind.Hero or PageItemKind.Link;
        internal bool HasButtons => Kind is PageItemKind.Buttons or PageItemKind.Hero;
    }

    /// <summary>A settings page for the 3D view: the window's page, described row by row by the host.</summary>
    public sealed class PageModel
    {
        public string Title, Overline; public List<PageItem> Items = new();
        /// <summary>The handle Esc / B / right click applies (a page inside a page goes back); null: they close the page.</summary>
        public int? BackId;
        /// <summary>The row to focus when the page opens (-1: the first one that can be focused).</summary>
        public int FocusRow = -1;
        /// <summary>Set by the host after an action: open this section's page instead (a sub-page such as Diagnostics).</summary>
        public string OpenSection;
    }

    /// <summary>
    /// Settings pages inside the full-screen view, in the library's style: option tiles, switches, sliders and pill buttons on a
    /// darkened backdrop. The host describes the page (<see cref="LibraryOptions.LoadPage"/>) and applies changes
    /// (<see cref="LibraryOptions.PageAction"/>) to the window's own controls, so both stay the same.
    /// Up / down: rows; left / right: options and sliders; A / Enter: choose; B / Esc: back to the library.
    /// </summary>
    public sealed unsafe partial class LibraryView
    {
        private PageModel _page;
        private string _pageId;
        private int _pageRow = -1, _pageSub;
        private float _pageScroll, _pageScrollTarget;
        private Task<PageModel> _pageTask;
        private double _pageRefreshAt;
        private readonly Dictionary<string, (IntPtr srv, int w, int h)> _textCache = new();
        private readonly List<(int row, int sub, float x0, float y0, float x1, float y1)> _pageHits = new();
        private const float PageTop = 0.17f, PageBottom = 0.94f;

        /// <summary>Opens a section's page in the view (from the menu).</summary>
        private void OpenPage(LibrarySection s)
        {
            if (_opt.LoadPage == null) { try { SectionRequested?.Invoke(s.Id); } catch { } return; }
            _pageItem = null; ReleaseImages();
            if (s.IsSetting) _lastSetting = s.Id;   // the gear opens this one next time
            _pageFollow = true; _sliderDrag = null;
            _pageId = s.Id; _page = null; _pageRow = -1; _pageSub = 0; _pageScroll = _pageScrollTarget = 0;
            string id = s.Id;
            _pageTask = Task.Run(() => _opt.LoadPage(id));
        }

        /// <summary>Opens a section's page in the view (the host or a test; the user opens it from the menu).</summary>
        public void ShowPage(string sectionId) { var s = _opt.Sections.FirstOrDefault(x => x.Id == sectionId); if (s != null) OpenPage(s); }

        private void ClosePage() { _pageNav = false; _panelWasOpen = false; _panelLastPage = null; _page = null; _pageId = null; _pageTask = null; _pageItem = null; ReleaseTextCache(); ReleaseImages(); }

        private bool PageOpen => _pageId != null;

        private void UpdatePage(double t)
        {
            if (_pageId == null) return;
            if (_pageTask != null && _pageTask.IsCompleted)
            {
                if (_pageTask.IsCompletedSuccessfully && _pageTask.Result?.OpenSection is string go && _opt.Sections.FirstOrDefault(s => s.Id == go) is { } target)
                {
                    _pageTask = null; bool nav = _pageNav; OpenPage(target); _pageNav = nav; return;   // the host asked for another page
                }
                if (_pageTask.IsCompletedSuccessfully && _pageTask.Result != null)
                {
                    var prev = _page;
                    _page = _pageTask.Result;
                    static string Shape(PageModel p) => p.Title + "|" + string.Join(",", p.Items.Select(i => (int)i.Kind));
                    bool other = prev == null || Shape(prev) != Shape(_page);   // another page (inside a title's page), or its pictures arrived
                    if (other && _page.FocusRow >= 0 && _page.FocusRow < _page.Items.Count && _page.Items[_page.FocusRow].Focusable) { _pageRow = _page.FocusRow; _pageSub = -1; _pageScroll = _pageScrollTarget = 0; }
                    if (_pageRow < 0 || _pageRow >= _page.Items.Count || !_page.Items[_pageRow].Focusable) { _pageRow = _page.Items.FindIndex(i => i.Focusable); _pageSub = -1; }
                    ClampSub();
                }
                else if (_pageItem != null && _pageTask.IsCompletedSuccessfully) { ClosePage(); return; }   // the title's page is done (hidden, removed, closed)
                _pageTask = null; _pageRefreshAt = t + (_pageItem != null ? 0.8 : 1.5);
            }
            if (_pageTask == null && _page != null && t > _pageRefreshAt)   // status texts change: read the page again now and then
                _pageTask = Task.Run(LoadCurrentPage());
        }

        private void ClampSub()
        {
            if (_page == null || _pageRow < 0) return;
            var it = _page.Items[_pageRow];
            if (it.Kind is PageItemKind.Choice or PageItemKind.Images) _pageSub = Math.Clamp(_pageSub < 0 ? Math.Max(0, it.Selected) : _pageSub, 0, Math.Max(0, it.Options.Length - 1));
            else if (it.HasButtons) _pageSub = Math.Clamp(_pageSub, 0, Math.Max(0, it.Options.Length - 1));
        }

        /// <summary>The page scrolls to keep the focused row in view (keys, controller); off after the wheel or a click.</summary>
        private bool _pageFollow = true;
        /// <summary>A slider being dragged with the mouse: its row and the track's ends.</summary>
        private (int row, float x0, float x1)? _sliderDrag;
        private double _sliderSentAt;

        private void PageMoveRow(int d)
        {
            _pageFollow = true;
            if (_page == null) return;
            int i = _pageRow;
            do { i += d; } while (i >= 0 && i < _page.Items.Count && !_page.Items[i].Focusable);
            if (i < 0 || i >= _page.Items.Count) return;
            _pageRow = i;
            var it = _page.Items[i];
            _pageSub = it.Kind is PageItemKind.Choice or PageItemKind.Images ? Math.Max(0, it.Selected) : 0;
        }

        private void PageMoveSub(int d)
        {
            if (_page == null || _pageRow < 0) return;
            var it = _page.Items[_pageRow];
            switch (it.Kind)
            {
                case PageItemKind.Choice when CycleChoice(it):    // long lists (and, in settings, long option texts) cycle in place
                    PageApply(it, (Math.Max(0, it.Selected) + d + it.Options.Length) % it.Options.Length); break;
                case PageItemKind.Choice: case PageItemKind.Buttons: case PageItemKind.Images: case PageItemKind.Hero:
                    _pageSub = Math.Clamp(_pageSub + d, 0, Math.Max(0, it.Options.Length - 1)); break;
                case PageItemKind.Slider:
                    double step = it.Step > 0 ? it.Step : (it.Max - it.Min) / 50;
                    PageApply(it, Math.Clamp(it.Value + d * step, it.Min, it.Max)); break;
                case PageItemKind.Toggle:
                    if ((d > 0) != it.On) PageApply(it, it.On ? 0 : 1); break;
            }
        }

        private void PageActivate()
        {
            if (_page == null || _pageRow < 0) return;
            var it = _page.Items[_pageRow];
            switch (it.Kind)
            {
                case PageItemKind.Choice: PageApply(it, CycleChoice(it) ? (Math.Max(0, it.Selected) + 1) % it.Options.Length : _pageSub); break;
                case PageItemKind.Toggle: PageApply(it, it.On ? 0 : 1); break;
                case PageItemKind.Buttons: case PageItemKind.Hero: PageApply(it, _pageSub); break;
                case PageItemKind.Images: if (it.Options.Length > 0) PageApply(it, _pageSub); break;
                case PageItemKind.Link: PageApply(it, 0); break;
            }
        }

        /// <summary>
        /// Esc / B / right click / the back arrow: a page inside a title's page goes back; a settings page returns to the settings
        /// menu it was opened from (with that page marked); any other page closes.
        /// </summary>
        private void PageBack()
        {
            if (_page?.BackId is int back && (_pageItem != null || PanelPage && !_pageNav)) { PageApply(new PageItem { Kind = PageItemKind.Buttons, Id = back }, 0); return; }
            if (PanelPage && !_pageNav && _opt.Sections.FirstOrDefault(s => s.Id == _pageId) is { Hidden: true, ParentId: string parent } && _opt.Sections.FirstOrDefault(s => s.Id == parent) is { } up) { OpenPage(up); return; }   // a sub-page: back to its parent
            if (PanelPage && PanelNav && !_pageNav) { _pageNav = true; return; }   // settings: back to the list on the left
            ClosePage();
        }

        /// <summary>Reads the open page again: a section's page from the window, or the title's own page.</summary>
        private Func<PageModel> LoadCurrentPage()
        {
            var item = _pageItem; string id = _pageId;
            if (item != null) { var f = _opt.ItemPage; return () => f?.Invoke(item); }
            return () => _opt.LoadPage(id);
        }

        /// <summary>Shows the change at once, then lets the host apply it to the window's control and reads the page back.</summary>
        private void PageApply(PageItem it, double value)
        {
            if (it.Id < 0 && _pageItem == null) { try { SectionRequested?.Invoke(_pageId); } catch { } return; }   // "open in the window"
            switch (it.Kind)
            {
                case PageItemKind.Choice: it.Selected = (int)value; break;
                case PageItemKind.Toggle: it.On = value > 0.5; break;
                case PageItemKind.Slider: it.Value = value; it.ValueText = null; break;
            }
            string id = _pageId; int handle = it.Id;
            var prev = _pageTask;
            if (_pageItem != null)
            {
                var item = _pageItem; var act = _opt.ItemPageAction;
                if (act == null) return;
                _pageTask = Task.Run(() => { try { prev?.Wait(); } catch { } return act(item, handle, value); });
                return;
            }
            if (_opt.PageAction == null) return;
            _pageTask = Task.Run(() => { try { prev?.Wait(); } catch { } return _opt.PageAction(id, handle, value); });
        }

        private bool PageKey(int vk)
        {
            if (!PageOpen) return false;
            if (PanelPage && _pageNav)
            {
                switch (vk)
                {
                    case 0x26: NavMove(-1); break;
                    case 0x28: NavMove(1); break;
                    case 0x27: case 0x0D: case 0x20: _pageNav = false; break;
                    case 0x1B: case 0x08: case 0x25: ClosePage(); break;
                    case 0x44: case 0x4D: return false;
                }
                return true;
            }
            switch (vk)
            {
                case 0x26: PageMoveRow(-1); break;
                case 0x28: PageMoveRow(1); break;
                case 0x25: if (PanelPage && PanelNav && !LeftMovesInRow()) _pageNav = true; else PageMoveSub(-1); break;
                case 0x27: PageMoveSub(1); break;
                case 0x0D: case 0x20: PageActivate(); break;
                case 0x1B: case 0x08: PageBack(); break;
                case 0x49: case 0x5D: if (_pageItem != null) ClosePage(); break;   // I again: the title's page closes
                case 0x21: for (int i = 0; i < 4; i++) PageMoveRow(-1); break;
                case 0x22: for (int i = 0; i < 4; i++) PageMoveRow(1); break;
                case 0x44: return false;                               // D: the 3D switch still works
                case 0x4D: return false;                               // M: the menu
            }
            return true;
        }

        private bool PagePad(Gamepad.Action a)
        {
            if (!PageOpen) return false;
            if (PanelPage && _pageNav)
            {
                switch (a)
                {
                    case Gamepad.Action.Up: NavMove(-1); break;
                    case Gamepad.Action.Down: NavMove(1); break;
                    case Gamepad.Action.Right: case Gamepad.Action.Accept: _pageNav = false; break;
                    case Gamepad.Action.Back: case Gamepad.Action.Left: ClosePage(); break;
                    case Gamepad.Action.Toggle3D: case Gamepad.Action.OpenMenu: return false;
                }
                return true;
            }
            switch (a)
            {
                case Gamepad.Action.Up: PageMoveRow(-1); break;
                case Gamepad.Action.Down: PageMoveRow(1); break;
                case Gamepad.Action.Left: if (PanelPage && PanelNav && !LeftMovesInRow()) _pageNav = true; else PageMoveSub(-1); break;
                case Gamepad.Action.Right: PageMoveSub(1); break;
                case Gamepad.Action.Accept: PageActivate(); break;
                case Gamepad.Action.Back: PageBack(); break;
                case Gamepad.Action.Menu: if (_pageItem != null) ClosePage(); break;   // Y again: the title's page closes
                case Gamepad.Action.PageLeft: for (int i = 0; i < 4; i++) PageMoveRow(-1); break;
                case Gamepad.Action.PageRight: for (int i = 0; i < 4; i++) PageMoveRow(1); break;
                case Gamepad.Action.Toggle3D: case Gamepad.Action.OpenMenu: return false;
            }
            return true;
        }

        private (float x0, float y0, float x1, float y1) _pageBack;

        private bool PageClick(int x, int y)
        {
            if (!PageOpen) return false;
            float u = x / (float)_outW, v = y / (float)_outH;
            if (u >= _pageBack.x0 && u <= _pageBack.x1 && v >= _pageBack.y0 && v <= _pageBack.y1) { PageBack(); return true; }
            if (PanelPage)
            {
                if (u >= _pageClose.x0 && u <= _pageClose.x1 && v >= _pageClose.y0 && v <= _pageClose.y1) { ClosePage(); return true; }
                foreach (var n in _navHits)
                    if (u >= n.x0 && u <= n.x1 && v >= n.y0 && v <= n.y1) { _pageNav = false; if (_opt.Sections[n.idx].Id != _pageId) OpenPage(_opt.Sections[n.idx]); return true; }
            }
            foreach (var h in _pageHits)
            {
                if (u < h.x0 || u > h.x1 || v < h.y0 || v > h.y1) continue;
                _pageNav = false; _pageFollow = false;
                _pageRow = h.row; var it = _page.Items[h.row];
                if (it.Kind == PageItemKind.Slider) { _sliderDrag = (h.row, h.x0, h.x1); _sliderSentAt = _clock.Elapsed.TotalSeconds; PageApply(it, it.Min + (it.Max - it.Min) * Math.Clamp((u - h.x0) / (h.x1 - h.x0), 0, 1)); }
                else { _pageSub = h.sub; PageActivate(); }
                return true;
            }
            return true;
        }

        private void PageHover(int x, int y)
        {
            if (!PageOpen || PanelPage) return;   // settings: hover is drawn by the rows and pills themselves; the keyboard focus stays put
            float u = x / (float)_outW, v = y / (float)_outH;
            foreach (var h in _pageHits) if (u >= h.x0 && u <= h.x1 && v >= h.y0 && v <= h.y1) { _pageRow = h.row; if (_page.Items[h.row].Kind is PageItemKind.Choice or PageItemKind.Buttons or PageItemKind.Images or PageItemKind.Hero) _pageSub = h.sub; }
        }

        private void PageWheel(int delta) { _pageFollow = false; _pageScrollTarget = Math.Max(0, _pageScrollTarget - delta / 120f * 0.08f); }

        /// <summary>The pointer moves with the left button held on a slider: its value follows (the host hears it ~15 times a second).</summary>
        private bool PageDrag(int x, bool down)
        {
            if (_sliderDrag is not { } d || _page == null || d.row >= _page.Items.Count) { _sliderDrag = null; return false; }
            var it = _page.Items[d.row];
            if (it.Kind != PageItemKind.Slider) { _sliderDrag = null; return false; }
            double v = it.Min + (it.Max - it.Min) * Math.Clamp((x / (float)_outW - d.x0) / Math.Max(1e-6f, d.x1 - d.x0), 0, 1);
            double now = _clock.Elapsed.TotalSeconds;
            if (!down) { _sliderDrag = null; PageApply(it, v); return true; }   // let go: the last value
            if (now - _sliderSentAt > 0.066) { _sliderSentAt = now; PageApply(it, v); }
            else { it.Value = v; it.ValueText = null; }   // shown at once; sent with the next step
            return true;
        }

        // ---------------------------------------------------------------- text
        private enum Ts { Title, Label, Note, Header, Option, Value, Icon, IconBig, Tab, Para, Tag }

        /// <summary>A cached text texture (coverage); notes wrap to two lines at <c>wrapPx</c>.</summary>
        private (IntPtr srv, int w, int h) TextTex(string s, Ts st)
        {
            s = Tr(s ?? "");
            string key = (int)st + "|" + s;
            if (_textCache.TryGetValue(key, out var c)) return c;
            (int px, int weight, string face, int track, int hpx) f = st switch
            {
                Ts.Title => (72, 700, Gdi.Display, -1, 96),
                Ts.Label => (40, 600, Gdi.Body, 0, 60),
                Ts.Note => (32, 400, Gdi.Body, 0, 88),
                Ts.Header => (30, 600, Gdi.Label, 4, 48),
                Ts.Option => (34, 600, Gdi.Body, 0, 52),
                Ts.Icon => (28, 400, "Segoe Fluent Icons", 0, 48),
                Ts.IconBig => (60, 400, "Segoe Fluent Icons", 0, 84),
                Ts.Tab => (36, 600, Gdi.Label, 3, 52),
                Ts.Para => (34, 400, Gdi.Body, 0, 230),
                Ts.Tag => (32, 500, Gdi.Label, 0, 48),
                _ => (34, 600, Gdi.Label, 1, 52),
            };
            string text = st == Ts.Header ? s.ToUpperInvariant() : s;
            int w = 0;
            if (st == Ts.Note || st == Ts.Para) w = st == Ts.Para ? 1600 : 1500;
            else Gdi.Render(1, 1, dc => { var ft = Gdi.Font(f.px, f.weight, f.face); Gdi.Select(dc, ft); Gdi.Tracking(dc, f.track); w = Gdi.Measure(dc, text) + Math.Max(0, f.track) * text.Length + (st is Ts.Icon or Ts.IconBig ? 0 : 8); Gdi.Delete(ft); });
            w = Math.Clamp(w, 8, 2400);
            var cov = Gdi.Render(w, f.hpx, dc =>
            {
                var ft = Gdi.Font(f.px, f.weight, f.face); Gdi.Select(dc, ft); Gdi.Tracking(dc, f.track);
                if (st == Ts.Note || st == Ts.Para) Gdi.Text(dc, text, 0, 0, w, f.hpx, 0x10 | 0x2000 | 0x4000);   // wraps; ends with … when longer (Para: about five lines)   // WORDBREAK | END_ELLIPSIS | WORD_ELLIPSIS (two lines)
                else Gdi.Text(dc, text, 0, 0, w, f.hpx, 0x4 | 0x20);
                Gdi.Delete(ft);
            });
            var r = (Srv((uint)w, (uint)f.hpx, cov, out _), w, f.hpx);
            if (_textCache.Count > 400) ReleaseTextCache();
            _textCache[key] = r;
            return r;
        }

        private void ReleaseTextCache() { foreach (var v in _textCache.Values) D3D.Release(v.srv); _textCache.Clear(); }

        /// <summary>Draws text with its top left at (x, y), <paramref name="h"/> high; returns its width on screen.</summary>
        private float Txt(string s, Ts st, float x, float y, float h, float alpha, float disp = 0, float r = 1, float g = 1, float b = 1, float maxW = 0)
        {
            var t = TextTex(s, st);
            float w = h * t.w / t.h / _A, u1 = 1;
            if (maxW > 0 && w > maxW) { u1 = maxW / w; w = maxW; }
            Quad(t.srv, 2, x, y, x + w, y + h, disp, alpha, 0, r, g, b, 1, 0, 0, u1, 1);
            return w;
        }

        // ---------------------------------------------------------------- drawing
        private void DrawPage()
        {
            if (PanelPage) { DrawPanelPage(); return; }
            _pageHits.Clear();
            bool hero = _page != null && _page.Items.Count > 0 && _page.Items[0].Kind == PageItemKind.Hero;
            if (hero) HeroBackground();   // a film's page: its backdrop large and bright, dark only where the text sits
            else
            {
                Quad(IntPtr.Zero, 1, -0.01f, 0, 1.01f, 1, 0, 0.78f, 0, 0.015f, 0.018f, 0.03f, 1);   // the backdrop stays faintly visible
                Quad(IntPtr.Zero, 3, 0, 0, 0.7f, 1, 0, 0.5f, 0, 0.0f, 0.0f, 0.02f, 1, g0: 0, g1: 0.2f, g2: 1);
            }
            float x0 = TabsLeft, colW = 0.62f;
            var sec = _opt.Sections.FirstOrDefault(s => s.Id == _pageId);
            // a round back button left of the title (B / Esc do the same): one step back, or back to the library
            float bs = 0.05f, bw = bs / _A, by = 0.077f + TopInset * 0.5f;
            bool overBack = _inside && _mouseX / (float)_outW >= x0 && _mouseX / (float)_outW <= x0 + bw && _mouseY / (float)_outH >= by && _mouseY / (float)_outH <= by + bs;
            RoundBtn(x0, by, bs, "", overBack, 1);   // back arrow, by the convention (LibraryView.Controls.cs)
            _pageBack = (x0, by, x0 + bw, by + bs);
            float tx = x0 + bw + 0.012f;
            if (!hero)   // the hero shows the title itself (logo or big type)
            {
                if (_page?.Overline is { Length: > 0 } ov) Txt(ov, Ts.Header, tx, 0.048f + TopInset * 0.5f, 0.022f, 0.6f);
                Txt(_page?.Title ?? sec?.Label ?? "", Ts.Title, tx, 0.072f + TopInset * 0.5f, 0.06f, 1, 0.002f);
            }
            float top0 = PageTop + TopInset * 0.5f;   // the rows start below the title, which moves down with the window bar (embedded view)
            if (_page == null) { Txt("Loading …", Ts.Note, x0, top0 + 0.02f, 0.05f, 0.6f); return; }

            // layout: row heights, then scroll so the focused row stays in view
            var items = _page.Items;
            var heights = items.Select(RowHeight).ToArray();
            float total = heights.Sum(), view = PageBottom - top0;
            if (_pageRow >= 0)
            {
                float top = heights.Take(_pageRow).Sum(), bot = top + heights[_pageRow];
                if (top - _pageScrollTarget < 0.02f) _pageScrollTarget = Math.Max(0, top - 0.06f);
                if (bot - _pageScrollTarget > view - 0.02f) _pageScrollTarget = bot - view + 0.06f;
            }
            _pageScrollTarget = Math.Clamp(_pageScrollTarget, 0, Math.Max(0, total - view + 0.04f));
            _pageScroll += (_pageScrollTarget - _pageScroll) * 0.25f;
            float y = top0 - _pageScroll;
            for (int i = 0; i < items.Count; i++)
            {
                float h = heights[i];
                if (y > top0 - 0.04f && y < PageBottom + 0.02f)
                {
                    // by the row's top: a row leaving at the top fades out before it reaches the title (long pages: setup guides)
                    float fade = Math.Clamp(Math.Min((y - top0 + 0.04f) / 0.04f, (PageBottom + 0.02f - y) / 0.04f), 0, 1);
                    DrawRow(i, items[i], x0, y, colW, h, fade);
                }
                y += h;
            }
            // scroll hint
            if (total > view && !hero)
            {
                float k = view / total, sy = top0 + (_pageScroll / total) * view;
                Quad(IntPtr.Zero, 1, x0 + colW + 0.02f, sy, x0 + colW + 0.024f, sy + view * k, 0, 0.35f, 0.002f, 1, 1, 1, 1);
            }
        }

        private static float RowHeight(PageItem it) => it.Kind switch
        {
            PageItemKind.Header => 0.07f,
            PageItemKind.Note => 0.058f,
            PageItemKind.Paragraph => Math.Clamp(0.022f + 0.033f * (float)Math.Ceiling((it.Text?.Length ?? 0) / 100.0), 0.06f, 0.15f),   // about 100 characters a line, up to four lines
            PageItemKind.Info => 0.058f,
            PageItemKind.Choice => it.Options.Length > 5 ? 0.095f : 0.135f,
            PageItemKind.Toggle => 0.085f,
            PageItemKind.Slider => 0.11f,
            PageItemKind.Buttons => it.Glyphs != null ? 0.15f : 0.095f,
            PageItemKind.Images => ImageTileH(it) + 0.085f,
            PageItemKind.Hero => HeroRowH,
            _ => 0.06f,
        };

        private void DrawRow(int i, PageItem it, float x0, float y, float colW, float h, float fade)
        {
            bool focus = i == _pageRow;
            float pop = focus ? 0.003f : 0;
            bool ownFocus = it.Kind is PageItemKind.Hero or PageItemKind.Buttons or PageItemKind.Choice;   // buttons show the focus themselves
            if (focus && !ownFocus) Quad(IntPtr.Zero, 1, x0 - 0.012f, y + 0.004f, x0 + colW + 0.012f, y + h - 0.004f, 0, 0.07f * fade, 0.018f, 1, 1, 1, 1);   // the hero's buttons show the focus themselves
            float lx = x0, lh = 0.032f;
            switch (it.Kind)
            {
                case PageItemKind.Header:
                    Txt(it.Label, Ts.Header, lx, y + h - 0.03f, 0.022f, 0.62f * fade);
                    Quad(IntPtr.Zero, 1, lx, y + h - 0.004f, lx + colW, y + h - 0.0025f, 0, 0.12f * fade, 0, 1, 1, 1, 1);
                    break;
                case PageItemKind.Paragraph:
                    Txt(it.Text, Ts.Para, lx, y + 0.006f, 0.13f, 0.88f * fade);
                    break;
                case PageItemKind.Note:
                case PageItemKind.Info:
                    Txt(it.Text, Ts.Note, lx, y + 0.006f, 0.046f, (it.Kind == PageItemKind.Info ? 0.85f : 0.55f) * fade, 0, it.Kind == PageItemKind.Info ? 0.75f : 1, it.Kind == PageItemKind.Info ? 0.88f : 1, 1);
                    break;
                case PageItemKind.Toggle:
                {
                    Txt(it.Label, Ts.Label, lx, y + (h - lh) / 2, lh, fade, pop, maxW: colW - 0.08f);
                    float sh = 0.04f, sw = sh * 1.8f / _A, sx = x0 + colW - sw, sy = y + (h - sh) / 2;
                    DrawSwitch(sx, sy, sw, sh, it.On ? 1 : 0, fade, pop);
                    _pageHits.Add((i, 0, x0, y, x0 + colW, y + h));
                    break;
                }
                case PageItemKind.Slider:
                {
                    Txt(it.Label, Ts.Label, lx, y + 0.012f, lh, fade, pop, maxW: colW - 0.12f);
                    string vt = it.ValueText ?? FormatValue(it);
                    var vtex = TextTex(vt, Ts.Value); float vh = 0.03f, vw = vh * vtex.w / vtex.h / _A;
                    Txt(vt, Ts.Value, x0 + colW - vw, y + 0.013f, vh, fade, pop, 0.55f, 0.8f, 1);
                    float by = y + 0.07f, bh = 0.008f, k = (float)((it.Value - it.Min) / Math.Max(1e-9, it.Max - it.Min));
                    Quad(IntPtr.Zero, 1, x0, by, x0 + colW, by + bh, 0, 0.25f * fade, bh / 2, 1, 1, 1, 1);
                    Quad(IntPtr.Zero, 1, x0, by, x0 + colW * k, by + bh, pop, fade, bh / 2, 0.2f, 0.62f, 1, 1);
                    float kd = focus ? 0.03f : 0.024f, kx = x0 + colW * k - kd / 2 / _A;
                    Quad(IntPtr.Zero, 1, kx, by + bh / 2 - kd / 2, kx + kd / _A, by + bh / 2 + kd / 2, pop, fade, kd / 2, 1, 1, 1, 1);
                    _pageHits.Add((i, 0, x0, by - 0.02f, x0 + colW, by + bh + 0.02f));
                    break;
                }
                case PageItemKind.Images:
                    DrawImageRow(i, it, x0, y, colW, h, fade, focus);
                    break;
                case PageItemKind.Hero:
                    DrawHero(i, it, x0, y, h, fade, focus);
                    break;
                case PageItemKind.Choice when it.Options.Length > 5:
                {
                    Txt(it.Label, Ts.Label, lx, y + 0.012f, lh, fade, pop, maxW: colW);
                    string val = it.Selected >= 0 && it.Selected < it.Options.Length ? it.Options[it.Selected] : "—";
                    // the value as a button by the convention (white when focused); left / right change it
                    string vtx = "‹   " + val + "   ›";
                    var vtt = TextTex(vtx, Ts.Option); float voh = 0.03f, vow = voh * vtt.w / vtt.h / _A, vph = 0.052f, vpy = y + 0.043f;
                    float vpw = Math.Min(Math.Max(vow + 0.04f, 0.2f), colW);
                    float vink = Btn(lx, vpy, lx + vpw, vpy + vph, vph / 2, focus, fade, disp: focus ? 0.002f : 0);
                    Txt(vtx, Ts.Option, lx + (vpw - Math.Min(vow, vpw - 0.04f)) / 2, vpy + (vph - voh) / 2, voh, fade, focus ? 0.002f : 0, vink, vink, vink, vpw - 0.04f);
                    _pageHits.Add((i, 0, lx, vpy, lx + vpw, vpy + vph));
                    break;
                }
                case PageItemKind.Buttons when it.Glyphs != null:
                {
                    // tiles: icon on top, label below; the focused one lit in the accent colour and lifted towards the viewer
                    float ty = y + 0.012f, th = 0.125f, gap = 0.012f, x = lx;
                    int n = it.Options.Length;
                    float tileW = Math.Min(0.15f, (colW - gap * (n - 1)) / Math.Max(1, n));
                    for (int k = 0; k < n; k++)
                    {
                        bool here = focus && k == _pageSub;
                        float d = here ? 0.002f : 0;
                        float ink = Btn(x, ty, x + tileW, ty + th, 0.02f, here, fade, disp: d);   // the convention: dark glass, white when focused
                        string g = k < it.Glyphs.Length ? it.Glyphs[k] : null;
                        if (!string.IsNullOrEmpty(g))
                        {
                            var gt = TextTex(g, Ts.IconBig); float gh = 0.045f, gw = gh * gt.w / gt.h / _A;
                            Txt(g, Ts.IconBig, x + (tileW - gw) / 2, ty + 0.02f, gh, fade, d, ink, ink, ink);
                        }
                        var tt = TextTex(it.Options[k], Ts.Option); float oh = 0.026f, ow = Math.Min(oh * tt.w / tt.h / _A, tileW - 0.014f);
                        Txt(it.Options[k], Ts.Option, x + (tileW - ow) / 2, ty + th - oh - 0.018f, oh, fade, d, ink, ink, ink, tileW - 0.014f);
                        _pageHits.Add((i, k, x, ty, x + tileW, ty + th));
                        x += tileW + gap;
                    }
                    break;
                }
                case PageItemKind.Choice:
                case PageItemKind.Buttons:
                {
                    bool choice = it.Kind == PageItemKind.Choice;
                    float ty;
                    if (choice) { Txt(it.Label, Ts.Label, lx, y + 0.012f, lh, fade, 0, maxW: colW); ty = y + 0.058f; } else ty = y + 0.016f;
                    float th = 0.06f, gap = 0.01f, x = lx;
                    int n = it.Options.Length;
                    float tileW = choice ? Math.Min(0.22f, (colW - gap * (n - 1)) / Math.Max(1, n)) : 0;
                    for (int k = 0; k < n; k++)
                    {
                        string o = it.Options[k];
                        var tt = TextTex(o, Ts.Option);
                        float oh = 0.03f, ow = oh * tt.w / tt.h / _A, w = choice ? tileW : ow + 0.04f;
                        if (!choice && x + w > x0 + colW + 0.001f && k > 0) break;   // no room left in the row
                        bool sel = choice && k == it.Selected, here = focus && k == _pageSub;
                        float d = here ? 0.002f : 0;
                        // the convention (LibraryView.Controls.cs): chosen or focused = white, focus on the chosen one = ringed
                        float ink = Btn(x, ty, x + w, ty + th, th / 2, sel || here, fade, ring: sel && here, disp: d);
                        float tx = x + Math.Max(0.008f, (w - Math.Min(ow, w - 0.016f)) / 2);
                        Txt(o, Ts.Option, tx, ty + (th - oh) / 2, oh, fade, d, ink, ink, ink, w - 0.016f);
                        _pageHits.Add((i, k, x, ty, x + w, ty + th));
                        x += w + gap;
                    }
                    break;
                }
            }
        }

        private static string FormatValue(PageItem it)
        {
            double v = it.Value, range = it.Max - it.Min;
            return range <= 1 ? v.ToString("0.000") : range <= 10 ? v.ToString("0.0") : v.ToString("0");
        }

        /// <summary>A switch: track (blue when on) and a white knob; <paramref name="on"/> 0..1.</summary>
        private void DrawSwitch(float x, float y, float w, float h, float on, float alpha, float disp)
        {
            float r = 0.35f + (0.20f - 0.35f) * on, g = 0.35f + (0.62f - 0.35f) * on, b = 0.38f + (1f - 0.38f) * on;
            Quad(IntPtr.Zero, 1, x, y, x + w, y + h, disp, 0.95f * alpha, h / 2, r, g, b, 1);
            float kd = h * 0.78f, kw = kd / _A, kx = x + (h - kd) / 2 / _A + (w - h / _A) * on, ky = y + (h - kd) / 2;
            Quad(IntPtr.Zero, 1, kx, ky, kx + kw, ky + kd, disp, alpha, kd / 2, 1, 1, 1, 1);
        }
    }
}
