using OdySee.Convert.Native;
namespace OdySee.Convert
{
    /// <summary>Layouts of the 3D library: rows like a TV app, a tile grid, or a cross bar like the PS3's.</summary>
    public enum LibraryStyle { Rows = 0, Tiles = 1, Xmb = 2, Coverflow = 3, Showcase = 4 }

    /// <summary>The tile and cross-bar layouts and the navigation that depends on the layout.</summary>
    public sealed unsafe partial class LibraryView
    {
        private IntPtr[] _catSrv = Array.Empty<IntPtr>();       // one centered label texture per row (tabs, categories)
        private int[] _catW = Array.Empty<int>();                // width of each label in its CatTexW px texture
        private float _tabScroll;
        private const int CatTexW = 768;                          // room for long names; the cross bar and grid title show the middle 512 px (8:1)
        private float _gridScroll, _xmbCat;
        private readonly Dictionary<int, float> _xmbItem = new();
        private readonly Dictionary<int, int> _rowFocus = new();
        private const int TileCols = 5;

        private void InitStyles()
        {
            _catSrv = new IntPtr[_opt.Rows.Count]; _catW = new int[_opt.Rows.Count];
            for (int r = 0; r < _opt.Rows.Count; r++)
            {
                string name = Tr(_opt.Rows[r].Name ?? "");
                var px = Gdi.Render(CatTexW, 64, dc =>
                {
                    var f = Gdi.Font(36, 600, Gdi.Label); Gdi.Select(dc, f); Gdi.Tracking(dc, 5);
                    string u = name.ToUpperInvariant();
                    _catW[r] = Math.Min(CatTexW, Gdi.Measure(dc, u) + u.Length * 5 + 24);   // + letter spacing (not in the measured width) + a little room
                    // left-aligned in the middle: DT_CENTER ignores the letter spacing and would push the name to the right
                    Gdi.Text(dc, u, (CatTexW - _catW[r]) / 2 + 12, 0, CatTexW, 64, 0x4 | 0x20);   // VCENTER | SINGLELINE
                    Gdi.Delete(f);
                });
                _catSrv[r] = Srv(CatTexW, 64, px, out _);
            }
            _xmbCat = _fr;
        }

        // ---------------------------------------------------------------- navigation (arrows, stick, wheel)
        private void Nav(int dr, int di)
        {
            if (_opt.Rows.Count == 0) return;
            switch (_opt.Style)
            {
                case LibraryStyle.Tiles:
                {
                    int n = _opt.Rows[_fr].Items.Count;
                    if (dr != 0) { int t = _fi + dr * TileCols; if (t >= 0 && t < n) _fi = t; else if (dr > 0 && _fi / TileCols < (n - 1) / TileCols) _fi = n - 1; }
                    if (di != 0) _fi = Math.Clamp(_fi + di, 0, Math.Max(0, n - 1));
                    break;
                }
                case LibraryStyle.Xmb:
                    if (di != 0) CatMove(di);                                    // left / right: categories
                    if (dr != 0) { _fi += dr; ClampFocus(); }                    // up / down: items
                    break;
                case LibraryStyle.Coverflow:
                case LibraryStyle.Showcase:
                    if (di != 0) { _fi += di; ClampFocus(); }                    // left / right: covers
                    if (dr != 0) CatMove(dr);                                    // up / down: categories
                    break;
                default: Move(dr, di); break;
            }
        }

        private void Page(int d)
        {
            switch (_opt.Style)
            {
                case LibraryStyle.Tiles: CatMove(d); break;                       // tabs
                case LibraryStyle.Xmb: case LibraryStyle.Coverflow: case LibraryStyle.Showcase: _fi += d * 5; ClampFocus(); break;
                default: Move(0, d * 5); break;
            }
        }

        private void CatMove(int d)
        {
            _rowFocus[_fr] = _fi;
            _fr = Math.Clamp(_fr + d, 0, _opt.Rows.Count - 1);
            _fi = _rowFocus.TryGetValue(_fr, out var f) ? f : 0;
            ClampFocus();
        }

        private void NextStyle()
        {
            _opt.Style = (LibraryStyle)(((int)_opt.Style + 1) % 5);
            try { StyleChanged?.Invoke(_opt.Style); } catch { }
        }

        private void UpdateStyles(float dt)
        {
            _xmbCat = Approach(_xmbCat, _fr, 10, dt);
            float cur = _xmbItem.TryGetValue(_fr, out var c) ? c : _fi;
            _xmbItem[_fr] = Approach(cur, _fi, 12, dt);
            int focusRow = _fi / TileCols;
            float target = _gridScroll;
            if (focusRow < _gridScroll) target = focusRow; else if (focusRow > _gridScroll + 1) target = focusRow - 1;
            _gridScroll = Approach(_gridScroll, target, 10, dt);
        }

        // ---------------------------------------------------------------- drawing helpers
        private void Backdrop(float alpha)
        {
            var it = _heroItem;
            if (it == null || it.BackSrv == IntPtr.Zero || alpha <= 0) return;
            float ia = it.BackW / (float)Math.Max(1, it.BackH), ra = _A;
            float u0 = 0, u1 = 1, v0 = 0, v1 = 1;
            if (ia > ra) { float w = ra / ia; u0 = 0.5f - w / 2; u1 = u0 + w; } else { float h = ia / ra; v0 = 0.5f - h / 2; v1 = v0 + h; }
            BackQuad(it, -0.01f, 0, 1.01f, 1, alpha * _heroFade, u0, v0, u1, v1);
        }

        private void Poster(LibraryItem it, int r, int i, float cx, float cy, float w, float h, bool focus, float alpha, bool collect)
        {
            float k = focus ? _focusAnim : 0, sc = 1 + 0.08f * k, disp = 0.003f * k;
            float hw = w / 2 * sc, hh = h / 2 * sc;
            Quad(it.PosterSrv, 0, cx - hw, cy - hh, cx + hw, cy + hh, disp, alpha * (focus ? 1 : 0.85f), 0.010f);
            ProgressBar(it, cx - hw, cy - hh, cx + hw, cy + hh, disp, alpha);
            if (focus) Quad(IntPtr.Zero, 4, cx - hw, cy - hh, cx + hw, cy + hh, disp, alpha * k, 0.010f, 1, 1, 1, 0.95f, g1: 0.004f);
            if (collect) _hits.Add((it, r, i, cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2));
        }

        /// <summary>
        /// A blurred dark copy of the hero text under it (texture rows <paramref name="v0"/>..1): faint copies on two rings
        /// around a small downward offset add up to a soft edge instead of one hard duplicate.
        /// </summary>
        private void SoftShadow(float x0, float y0, float x1, float y1, float alpha, float v0)
        {
            const int N = 12; float oy = 0.0018f, ox = oy / _A;
            Quad(_heroSrv, 2, x0 + ox, y0 + oy, x1 + ox, y1 + oy, 0, alpha * 0.10f, 0, 0, 0, 0, 1, 0, v0, 1, 1);
            foreach (float r in new[] { 0.0016f, 0.0034f })
                for (int i = 0; i < N; i++)
                {
                    double t = i * Math.PI * 2 / N;
                    float dx = (float)Math.Cos(t) * r / _A, dy = (float)Math.Sin(t) * r;
                    Quad(_heroSrv, 2, x0 + ox + dx, y0 + oy + dy, x1 + ox + dx, y1 + oy + dy, 0, alpha * (r < 0.002f ? 0.075f : 0.04f), 0, 0, 0, 0, 1, 0, v0, 1, 1);
                }
        }

        /// <summary>The focused title's text block (title, meta line, summary); with a logo the logo replaces the title, on the screen
        /// plane (in front of the art it ghosted on the Odyssey).</summary>
        private void HeroText(float x, float y, float w, float alpha)
        {
            float h = w * _A * HeroH / HeroW;
            var it = _heroItem;
            float spx = h / HeroH;
            DrawTags(_heroTags, x, y + 165 * spx, 52 * spx, _heroFade * alpha, w);   // the tags line (162..222 px of the text picture)
            if (it != null && it.LogoSrv != IntPtr.Zero && it.LogoH > 0)
            {
                const float TitlePx = 150, RestPx = 156;                 // the texture: title 0..150 px, meta line and summary below
                float th = h * TitlePx / HeroH, la = it.LogoW / (float)it.LogoH;
                float lh = th * 1.25f, lw = lh * la / _A;
                if (lw > w * 0.75f) { lw = w * 0.75f; lh = lw * _A / la; }
                float gap = 14 * spx;   // room between the logo and the tags under it
                Quad(it.LogoSrv, 7, x, y + th - lh - gap, x + lw, y + th - gap, 0, _heroFade * alpha);
                float ry = y + h * RestPx / HeroH, v0 = RestPx / HeroH;
                SoftShadow(x, ry, x + w, y + h, _heroFade * alpha, v0);
                Quad(_heroSrv, 2, x, ry, x + w, y + h, 0, _heroFade * alpha, 0, 0.96f, 0.96f, 0.96f, 1, 0, v0, 1, 1);
                return;
            }
            SoftShadow(x, y, x + w, y + h, _heroFade * alpha, 0);   // soft shadow: readable over any world
            Quad(_heroSrv, 2, x, y, x + w, y + h, 0, _heroFade * alpha, 0, 0.96f, 0.96f, 0.96f, 1);
        }

        /// <summary>
        /// The rows as tabs from <paramref name="x0"/> to <paramref name="x1"/>, each as wide as its name; the strip scrolls so the
        /// selected tab stays in view, tabs at the edge fade out. <paramref name="pill"/>: a soft pill behind the selected tab, else a line under it.
        /// </summary>
        private void DrawTabs(float x0, float x1, float y, float h, bool pill)
        {
            int n = _opt.Rows.Count;
            if (n == 0) return;
            float px = h / 64f / _A, pad = 26 * px, gap = 0.010f;   // screen width per texture pixel; room around the name
            var xs = new float[n + 1];
            for (int r = 0; r < n; r++) xs[r + 1] = xs[r] + (_catW.Length > r ? _catW[r] : CatTexW) * px + 2 * pad + gap;
            float total = xs[n] - gap, room = x1 - x0;
            float target = 0;
            if (total > room) target = Math.Clamp(xs[_fr] + (xs[_fr + 1] - gap - xs[_fr]) / 2 - room / 2, 0, total - room);   // centre the selected tab
            _tabScroll += (target - _tabScroll) * 0.2f;
            for (int r = 0; r < n; r++)
            {
                float a0 = x0 + xs[r] - _tabScroll, w = xs[r + 1] - xs[r] - gap, a1 = a0 + w;
                if (a1 < x0 - 0.001f || a0 > x1 + 0.001f) continue;
                float vis = Math.Clamp(Math.Min((a1 - x0) / w, (x1 - a0) / w), 0, 1); vis *= vis;   // partly outside: fade (quickly)
                if (vis <= 0.05f) continue;
                bool sel = r == _fr;
                float tw = (_catW.Length > r ? _catW[r] : CatTexW) * px, u0 = 0.5f - tw / px / (2f * CatTexW), u1 = 1 - u0;
                if (sel && pill) Quad(IntPtr.Zero, 1, Math.Max(a0, x0), y, Math.Min(a1, x1), y + h, 0, vis, h / 2, 0.0f, 0.9f, 0.94f, 0.22f);
                // the name, clipped to the strip (a tab half outside is cut there and faded)
                float t0 = a0 + pad, t1 = a1 - pad, c0 = Math.Max(t0, x0), c1 = Math.Min(t1, x1);
                if (c1 > c0)
                {
                    float k0 = (c0 - t0) / (t1 - t0), k1 = (c1 - t0) / (t1 - t0);
                    Quad(_catSrv[r], 2, c0, y, c1, y + h, 0, (sel ? 1 : pill ? 0.55f : 0.5f) * vis, 0, 1, 1, 1, 1, u0 + (u1 - u0) * k0, 0, u0 + (u1 - u0) * k1, 1);
                }
                if (sel && !pill) Quad(IntPtr.Zero, 1, a0 + w * 0.38f, y + h + 0.006f, a1 - w * 0.38f, y + h + 0.010f, 0, vis, 0.002f, 1, 1, 1, 0.9f);
            }
        }

        private bool OverWorld => _opt.World >= LibraryWorld.Moon;

        // ---------------------------------------------------------------- tiles: tabs on top, a grid of covers, the focused title on the right
        private void DrawTiles(bool collect)
        {
            float A = _A;
            if (!OverWorld) Backdrop(0.28f);
            DrawTabs(TabsLeft, 0.38f, 0.06f + TopInset, 0.16f * A / 8f, true);
            // grid (left 60 %)
            if (_opt.Rows.Count == 0) return;
            var items = _opt.Rows[_fr].Items;
            float right = 0.62f, gap = 0.012f;
            float pw = (right - Margin - gap * (TileCols - 1)) / TileCols, ph = pw * A * 1.5f, top = 0.16f, pitch = ph + 0.035f;
            for (int i = 0; i < items.Count; i++)
            {
                int gr = i / TileCols, gc = i % TileCols;
                float y = top + (gr - _gridScroll) * pitch;
                if (y > 1.02f || y + ph < top - 0.05f) continue;
                float alpha = Math.Clamp(1 - (top - y) / (pitch * 0.6f), 0, 1);
                float x = Margin + gc * (pw + gap);
                Poster(items[i], _fr, i, x + pw / 2, y + ph / 2, pw, ph, i == _fi, alpha, collect);
            }
            // focused: big cover and its text on the right
            var f = Focused;
            if (f != null)
            {
                float bh = 0.40f, bw = bh / 1.5f / A, bx = 0.66f;
                Quad(f.PosterSrv, 0, bx, 0.16f, bx + bw, 0.16f + bh, 0.002f, _heroFade, 0.012f);
                HeroText(bx, 0.59f, 0.31f, 1);
            }
        }

        // ---------------------------------------------------------------- cross bar: categories across, the items of one category down
        private void DrawXmb(bool collect)
        {
            float A = _A;
            if (!OverWorld)
            {
                Backdrop(0.22f);
                // soft light band like the console's wave
                Quad(IntPtr.Zero, 3, -0.01f, 0.18f, 1.01f, 0.48f, -0.002f, 0.35f, 0, 0.25f, 0.55f, 0.85f, 0.35f, g0: 1, g1: 0, g2: 1);
            }
            const float barY = 0.26f, catW = 0.17f, cx0 = 0.20f, sp = 0.17f;
            float catH = catW * A / 8f;   // label texture is 8:1: keep its aspect
            for (int r = 0; r < _opt.Rows.Count; r++)
            {
                float x = cx0 + (r - _xmbCat) * sp;
                if (x < -0.1f || x > 1.1f) continue;
                bool sel = r == _fr;
                float a = Math.Clamp(1 - Math.Abs(r - _xmbCat) * 0.45f, 0.35f, 1);
                Quad(_catSrv[r], 2, x - catW / 2, barY, x + catW / 2, barY + catH, 0, sel ? 1 : a * 0.7f, 0, 1, 1, 1, 1, 0.5f - 256f / CatTexW, 0, 0.5f + 256f / CatTexW, 1);
                if (sel) Quad(IntPtr.Zero, 1, x - 0.025f, barY + catH + 0.004f, x + 0.025f, barY + catH + 0.008f, 0, 1, 0.002f, 0.0f, 0.9f, 0.94f, 1);
            }
            if (_opt.Rows.Count == 0) return;
            var items = _opt.Rows[_fr].Items;
            float fi = _xmbItem.TryGetValue(_fr, out var v) ? v : _fi;
            const float big = 0.27f, small = 0.11f, focusTop = 0.36f, step = 0.125f;
            for (int i = 0; i < items.Count; i++)
            {
                float rel = i - fi;
                if (rel < -3.5f || rel > 6) continue;
                // size: big when focused, small otherwise; position: focused under the bar, the next ones below, earlier ones above the bar
                float t = Math.Clamp(Math.Abs(rel), 0, 1), h = big + (small - big) * t, top;
                if (rel >= 0) top = rel <= 1 ? focusTop + rel * (big + 0.02f) : focusTop + big + 0.02f + (rel - 1) * step;
                else top = rel >= -1 ? focusTop + rel * (focusTop - (barY - 0.02f - small)) : barY - 0.02f - small + (rel + 1) * step;
                if (top > 1.02f || top + h < -0.02f) continue;
                float w = h / 1.5f / A, alpha = rel < -0.5f ? 0.5f : 1;
                Poster(items[i], _fr, i, cx0, top + h / 2, w, h, i == _fi, alpha, collect);
            }
            HeroText(cx0 + big / 1.5f / A / 2 + 0.03f, focusTop + 0.01f, 0.5f, 1);
        }

        // ---------------------------------------------------------------- coverflow: covers turned into depth, the focused one facing you
        /// <summary>A textured quad with four free corners (projected screen x / y, perspective w) and its own depth per corner.</summary>
        private void Quad4(IntPtr srv, float[] x, float[] y, float[] w, float[] depth, float alpha, float v0 = 0, float v1 = 1, float radius = 0, float fade = 0)
        {
            if (alpha <= 0.003f) return;
            if (D3D.Map(_ctx, _cb, D3D.MAP_WRITE_DISCARD, 0, out var m) < 0) return;
            float* p = (float*)m.pData;
            float minX = Math.Min(x[0], x[2]), maxX = Math.Max(x[1], x[3]), minY = Math.Min(y[0], y[1]), maxY = Math.Max(y[2], y[3]);
            p[0] = minX; p[1] = minY; p[2] = maxX; p[3] = maxY;
            p[4] = 0; p[5] = v0; p[6] = 1; p[7] = v1;
            p[8] = 0; p[9] = alpha; p[10] = radius; p[11] = _A;
            p[12] = 1; p[13] = 1; p[14] = 1; p[15] = 1;
            p[16] = 0; p[17] = fade; p[18] = 1; p[19] = 1f / _outH;
            // stereo: every corner gets its own disparity from its depth (behind the screen = negative, like the other layers)
            for (int i = 0; i < 4; i++) { p[20 + i] = x[i] + _side * (-0.006f * depth[i] * _opt.Depth + _opt.Convergence * 0.001f); p[24 + i] = y[i]; p[28 + i] = w[i]; }
            D3D.Unmap(_ctx, _cb);
            D3D.PSSetSRVs(_ctx, srv == IntPtr.Zero ? _whiteSrv : srv);
            D3D.Draw(_ctx, 6);
        }

        private void DrawCoverflow(bool collect)
        {
            float A = _A;
            if (!OverWorld) Backdrop(0.25f);
            if (_opt.Rows.Count == 0) return;
            // category on top
            float cw = 0.22f, ch = cw * A / 8f;
            Quad(_catSrv[_fr], 2, 0.5f - cw / 2, 0.06f, 0.5f + cw / 2, 0.06f + ch, 0, 1, 0, 1, 1, 1, 1, 0.5f - 256f / CatTexW, 0, 0.5f + 256f / CatTexW, 1);
            var items = _opt.Rows[_fr].Items;
            float fi = _xmbItem.TryGetValue(_fr, out var v) ? v : _fi;
            const float H = 0.40f, cy = 0.43f, persp = 1.15f;
            float hw = H / 3f;                                           // half width in screen-height units (covers are 2:3)
            var order = Enumerable.Range(0, items.Count).Where(i => Math.Abs(i - fi) < 7).OrderByDescending(i => Math.Abs(i - fi)).ToList();
            foreach (int i in order)
            {
                float rel = i - fi, a = Math.Clamp(rel, -1, 1);
                float ang = a * 0.95f;                                   // ~55 degrees at the side
                float cx = rel == 0 ? 0 : Math.Sign(rel) * (Math.Abs(a) * 0.34f + Math.Max(0, Math.Abs(rel) - 1) * 0.11f);   // centre offset (height units)
                float z = Math.Abs(a) * 0.22f - (i == _fi ? 0.04f * _focusAnim : 0);   // side covers further back; the focused one a little in front
                float c = MathF.Cos(ang), s = MathF.Sin(ang);
                float[] X = new float[4], Y = new float[4], W = new float[4], Z = new float[4];
                float[] lx = { -hw, hw, -hw, hw }, ly = { -H / 2, -H / 2, H / 2, H / 2 };
                for (int k = 0; k < 4; k++)
                {
                    float xx = cx + lx[k] * c, zz = z + lx[k] * s;    // rotate around the vertical axis
                    float ww = 1 + zz * persp;
                    X[k] = 0.5f + xx / ww / A; Y[k] = cy + ly[k] / ww; W[k] = ww; Z[k] = zz;
                }
                float alpha = Math.Clamp(1.4f - Math.Abs(rel) * 0.18f, 0.3f, 1);
                // reflection on the floor: mirrored at the bottom edge, faint
                float gap = 0.006f;
                float[] RY = { Y[2] + gap, Y[3] + gap, Y[2] + gap + (Y[2] - Y[0]) * 0.45f, Y[3] + gap + (Y[3] - Y[1]) * 0.45f };
                Quad4(items[i].PosterSrv, new[] { X[2], X[3], X[2], X[3] }, RY, new[] { W[2], W[3], W[2], W[3] }, new[] { Z[2], Z[3], Z[2], Z[3] }, alpha * 0.22f, 1, 0.55f, 0, 1);
                Quad4(items[i].PosterSrv, X, Y, W, Z, alpha, 0, 1, 0.006f);
                if (collect) _hits.Add((items[i], _fr, i, Math.Min(X[0], X[2]), Math.Min(Y[0], Y[1]), Math.Max(X[1], X[3]), Math.Max(Y[2], Y[3])));
            }
            HeroText(0.5f - 0.21f, 0.80f, 0.42f, 1);
        }
    }
}
