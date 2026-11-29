using System.Globalization;
using OdySee.Convert.Native;

namespace OdySee.Convert
{
    /// <summary>
    /// Showcase layout: the focused title's key art fills the screen (in 3D with its depth map), its logo, a short text, a play
    /// button and info chips on the left; the row of square tiles along the bottom; the rows as tabs on top.
    /// </summary>
    public sealed unsafe partial class LibraryView
    {
        private const int ShowW = 1600, ShowH = 300, ChipW = 1400, ChipH = 64, ChipPad = 22, ChipGap = 16;
        private IntPtr _showTex, _showSrv, _chipTex, _chipSrv, _clockTex, _clockSrv, _playSrv;
        private readonly List<(int x0, int x1)> _chips = new();
        private int _chipTotal;
        private string _clockText;

        private void EnsureShowcase()
        {
            if (_showTex != IntPtr.Zero) return;
            _showTex = Tex(ShowW, ShowH, null); _showSrv = D3D.CreateSRV(_dev, _showTex);
            _chipTex = Tex(ChipW, ChipH, null); _chipSrv = D3D.CreateSRV(_dev, _chipTex);
            _clockTex = Tex(320, 64, null); _clockSrv = D3D.CreateSRV(_dev, _clockTex);
            var play = Gdi.Render(512, 96, dc =>
            {
                var f = Gdi.Font(44, 600, Gdi.Body); Gdi.Select(dc, f);
                Gdi.Text(dc, "▶   " + Tr("Play in 3D"), 0, 0, 512, 96, 0x1 | 0x4 | 0x20);
                Gdi.Delete(f);
            });
            _playSrv = Srv(512, 96, play, out _);
        }

        private void ReleaseShowcase()
        {
            foreach (var p in new[] { _showSrv, _showTex, _chipSrv, _chipTex, _clockSrv, _clockTex, _playSrv }) D3D.Release(p);
            _showTex = _showSrv = _chipTex = _chipSrv = _clockTex = _clockSrv = _playSrv = IntPtr.Zero;
        }

        /// <summary>Title (used when there is no logo) and the short text; the meta parts as chips.</summary>
        private void RenderShowcaseText(LibraryItem it)
        {
            EnsureShowcase();
            var px = Gdi.Render(ShowW, ShowH, dc =>
            {
                var title = Gdi.Font(112, 700, Gdi.Display); var body = Gdi.Font(42, 400, Gdi.Body);
                Gdi.Select(dc, title); Gdi.Tracking(dc, -2); Gdi.Text(dc, it.Title ?? "", 0, 0, ShowW, 150, 0x24 | 0x8000); Gdi.Tracking(dc, 0);
                Gdi.Select(dc, body); Gdi.Text(dc, it.Details ? "" : it.Overview ?? "", 0, 170, (int)(ShowW * 0.9), ShowH - 172, 0x10 | 0x4000 | 0x2000);
                Gdi.Delete(title); Gdi.Delete(body);
            });
            fixed (byte* p = px) D3D.UpdateSubresource(_ctx, _showTex, p, ShowW * 4);
            var parts = (it.Meta ?? "").Split('·', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(s => s.Length > 0).Take(6).ToList();
            _chips.Clear();
            var cpx = Gdi.Render(ChipW, ChipH, dc =>
            {
                var f = Gdi.Font(30, 600, Gdi.Label); Gdi.Select(dc, f); Gdi.Tracking(dc, 2);
                int x = 0;
                foreach (var s in parts)
                {
                    string u = s.ToUpperInvariant();
                    int w = Gdi.Measure(dc, u) + u.Length * 2 + ChipPad * 2;   // + letter spacing (not in the measured width)
                    if (x + w > ChipW) break;
                    Gdi.Text(dc, u, x + ChipPad, 0, w, ChipH, 0x4 | 0x20);
                    _chips.Add((x, x + w)); x += w + ChipGap;
                }
                _chipTotal = Math.Max(0, x - ChipGap);
                Gdi.Delete(f);
            });
            fixed (byte* p = cpx) D3D.UpdateSubresource(_ctx, _chipTex, p, ChipW * 4);
        }

        private void UpdateClock()
        {
            string s = DateTime.Now.ToString("t", CultureInfo.CurrentCulture);
            if (s == _clockText) return;
            _clockText = s;
            var px = Gdi.Render(320, 64, dc => { var f = Gdi.Font(44, 300, Gdi.Display); Gdi.Select(dc, f); Gdi.Text(dc, s, 0, 0, 320, 64, 0x2 | 0x4 | 0x20); Gdi.Delete(f); });
            fixed (byte* p = px) D3D.UpdateSubresource(_ctx, _clockTex, p, 320 * 4);
        }

        /// <summary>Key art over the whole screen, cropped to fill it.</summary>
        private void ShowBack(LibraryItem it, float alpha)
        {
            if (it == null || it.BackSrv == IntPtr.Zero || alpha <= 0) return;
            float ia = it.BackW / (float)Math.Max(1, it.BackH), ra = _A;
            float u0 = 0, u1 = 1, v0 = 0, v1 = 1;
            if (ia > ra) { float w = ra / ia; u0 = 0.5f - w / 2 + 0.12f * w; u1 = u0 + w; if (u1 > 1) { u0 -= u1 - 1; u1 = 1; } }   // keep the right part (where key art puts its hero)
            else { float h = ia / ra; v0 = 0.5f - h / 2; v1 = v0 + h; }
            BackQuad(it, -0.01f, 0, 1.01f, 1, alpha, u0, v0, u1, v1);
        }

        private void DrawShowcase(bool collect)
        {
            EnsureShowcase();
            float A = _A;
            ShowBack(_heroPrev, PrevBackAlpha);
            ShowBack(_heroItem, _heroFade);
            // shading so the text stays readable: from the left, from the bottom, a little from the top
            Quad(IntPtr.Zero, 3, 0, 0, 0.78f, 1, 0, 0.88f, 0, 0.02f, 0.02f, 0.04f, 1, g0: 0, g1: 0.22f, g2: 1);
            Quad(IntPtr.Zero, 3, 0, 0.52f, 1, 1, 0, 0.92f, 0, 0.02f, 0.02f, 0.04f, 1, g0: 1, g1: 0, g2: 0.8f);
            Quad(IntPtr.Zero, 3, 0, 0, 1, 0.2f, 0, 0.6f, 0, 0.02f, 0.02f, 0.04f, 1, g0: 1, g1: 1, g2: 0);
            // rows as tabs, clock
            DrawTabs(TabsLeft, 0.38f, 0.05f + TopInset, 0.15f * A / 8f, false);
            UpdateClock();
            { float ch = 0.045f, cw = ch * 5 / A; Quad(_clockSrv, 2, 1 - Margin - cw, 0.085f + TopInset, 1 - Margin, 0.085f + TopInset + ch, 0, 0.9f, 0, 1, 1, 1, 1); }
            if (_opt.Rows.Count == 0) return;

            var f = Focused;
            // logo (or the title as text), the short text under it
            float textTop;
            float sw = 0.44f, spx = sw * A / ShowW;                         // show texture: screen height per pixel
            const float ly1 = 0.50f, LogoDisp = 0.006f;                    // logo bottom; the logo floats clearly in front of the art
            if (f != null && f.LogoSrv != IntPtr.Zero)
            {
                float la = f.LogoW / (float)Math.Max(1, f.LogoH);
                float lh = Math.Min(0.19f, 0.30f * A / la), lw = lh * la / A;
                Quad(f.LogoSrv, 7, Margin, ly1 - lh, Margin + lw, ly1, LogoDisp, _heroFade);
                textTop = ly1 + 0.03f;
            }
            else
            {
                float ty0 = ly1 - 150 * spx;
                Quad(_showSrv, 2, Margin + 0.0016f, ty0 + 0.0028f, Margin + sw + 0.0016f, ty0 + 150 * spx + 0.0028f, 0, _heroFade * 0.5f, 0, 0, 0, 0, 1, 0, 0, 1, 150f / ShowH);
                Quad(_showSrv, 2, Margin, ty0, Margin + sw, ty0 + 150 * spx, LogoDisp, _heroFade, 0, 0.97f, 0.97f, 0.97f, 1, 0, 0, 1, 150f / ShowH);
                textTop = ly1 + 0.02f;
            }
            Quad(_showSrv, 2, Margin, textTop, Margin + sw, textTop + (ShowH - 170) * spx, 0, _heroFade * 0.92f, 0, 0.92f, 0.92f, 0.92f, 1, 0, 170f / ShowH, 1, 1);

            // play button and chips
            float by = 0.625f, bh = 0.062f, bw = bh * (512f / 96f) / A * 0.92f;
            Quad(IntPtr.Zero, 1, Margin, by, Margin + bw, by + bh, 0.002f, 0.95f, bh / 2, 0.96f, 0.96f, 0.96f, 1);
            Quad(_playSrv, 2, Margin, by, Margin + bw, by + bh, 0.002f, 1, 0, 0.06f, 0.06f, 0.08f, 1);
            if (collect && f != null) _hits.Add((f, _fr, _fi, Margin, by, Margin + bw, by + bh));
            if (_chips.Count > 0)
            {
                float chh = 0.046f, cpx = chh / ChipH / A;                   // chip texture: screen width per pixel
                float cx0 = 1 - Margin - _chipTotal * cpx, cy = by + (bh - chh) / 2;
                foreach (var (x0, x1) in _chips) Quad(IntPtr.Zero, 1, cx0 + x0 * cpx, cy, cx0 + x1 * cpx, cy + chh, 0.001f, 0.75f, 0.01f, 0.03f, 0.03f, 0.05f, 1);
                Quad(_chipSrv, 2, cx0, cy, cx0 + ChipW * cpx, cy + chh, 0.001f, _heroFade, 0, 1, 1, 1, 1);
            }

            // the row: box art (2:3) along the bottom; the focused cover is bigger and stands in front of the others
            var items = _opt.Rows[_fr].Items;
            float fi = _xmbItem.TryGetValue(_fr, out var fv) ? fv : _fi;
            const float small = 0.165f, big = 0.215f, gap = 0.014f, bottom = 0.955f, box = 2f / 3f;
            float pitch = (small * box + gap) / A, extra = (big - small) * box / A;
            for (int i = 0; i < items.Count; i++)
            {
                float rel = i - fi;
                float room = 0.012f / A;                                        // extra space around the focused cover (it stands out in depth)
                float x0 = Margin + rel * pitch + (rel > 0 ? (extra + 2 * room) * Math.Min(1, rel) : 0) + room * (1 - Math.Min(1, Math.Abs(rel)));
                float k = 1 - Math.Min(1, Math.Abs(rel)), s = small + (big - small) * k, w = s * box / A;
                if (x0 > 1.05f || x0 + w < -0.05f) continue;
                float alpha = rel < -0.5f ? Math.Clamp(1 + (rel + 0.5f) * 0.9f, 0, 0.6f) : 1;
                var it = items[i];
                float pa = it.PosterW > 0 ? it.PosterW / (float)it.PosterH : 256f / 384f;
                float u0 = 0, u1 = 1, v1 = 1;                                 // fill the 2:3 box: wide art cropped at the sides, tall art from the top
                if (pa > box) { float cw = box / pa; u0 = 0.5f - cw / 2; u1 = u0 + cw; } else v1 = pa / box;
                float disp = 0.0012f + 0.0063f * k * k;                       // the focused cover clearly in front (eased while moving)
                if (k > 0.01f) Quad(IntPtr.Zero, 1, x0 + 0.004f / A, bottom - s + 0.008f, x0 + w + 0.004f / A, bottom + 0.008f, 0.0012f, 0.45f * k * alpha, 0.014f, 0, 0, 0, 1);   // its shadow on the row
                Quad(it.PosterSrv, 0, x0, bottom - s, x0 + w, bottom, disp, alpha, 0.012f, u0: u0, u1: u1, v1: v1);
                ProgressBar(it, x0, bottom - s, x0 + w, bottom, disp, alpha);
                if (i == _fi) Quad(IntPtr.Zero, 4, x0, bottom - s, x0 + w, bottom, disp, _focusAnim, 0.012f, 1, 1, 1, 0.95f, g1: 0.004f);
                if (collect) _hits.Add((it, _fr, i, x0, bottom - s, x0 + w, bottom));
            }
        }
    }
}
