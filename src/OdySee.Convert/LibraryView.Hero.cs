namespace OdySee.Convert
{
    /// <summary>
    /// The head of a film's or show's page, like a streaming app's title page: the backdrop large and bright across the screen,
    /// dark only behind the text on the left and at the bottom; the title logo (or the title in big type), the info line
    /// (genre · year · length), small badges (3D kind, picture, rating, subtitles), a white Play pill with the watched share
    /// under it, glass pills for the other actions (subtitles, from the start), and the description. The page's other rows
    /// (episodes, artwork, library) follow below it and come up when scrolling. Everything sits on the screen plane (no ghosting
    /// on the Odyssey); only the focused button lifts a little.
    /// </summary>
    public sealed unsafe partial class LibraryView
    {
        private const float HeroRowH = 0.66f;

        private void HeroBackground()
        {
            var it = _pageItem;
            if (it != null && it == _heroItem && it.BackSrv != IntPtr.Zero) Backdrop(1);
            else Quad(IntPtr.Zero, 1, -0.01f, 0, 1.01f, 1, 0, 1, 0, 0.03f, 0.035f, 0.05f, 1);
            // dark behind the text (left) and at the bottom, where the rows below come up; the picture stays bright on the right
            Quad(IntPtr.Zero, 3, -0.01f, 0, 0.82f, 1, 0, 0.92f, 0, 0.02f, 0.025f, 0.035f, 1, g0: 0, g1: 0.15f, g2: 1);
            Quad(IntPtr.Zero, 3, -0.01f, 0.42f, 1.01f, 1.001f, 0, 1, 0, 0.02f, 0.025f, 0.035f, 1, g0: 1, g1: 0.05f, g2: 0.95f);
            Quad(IntPtr.Zero, 3, -0.01f, 0, 1.01f, 0.2f, 0, 0.5f, 0, 0.02f, 0.025f, 0.035f, 1, g0: 1, g1: 1, g2: 0);   // the top bar reads
            float dim = Math.Clamp(_pageScroll / 0.35f, 0, 1);                           // scrolled to the rows: the picture steps back
            if (dim > 0) Quad(IntPtr.Zero, 1, -0.01f, 0, 1.01f, 1, 0, 0.8f * dim, 0, 0.02f, 0.025f, 0.035f, 1);
        }

        private void DrawHero(int row, PageItem it, float x0, float y, float h, float fade, bool focus)
        {
            if (fade <= 0.01f) return;
            var item = _pageItem;
            float textW = 0.48f;

            // the title: its logo, else the name in big type
            float ly1 = y + 0.2f;
            if (item != null && item.LogoSrv != IntPtr.Zero && item.LogoH > 0)
            {
                float la = item.LogoW / (float)item.LogoH;
                float lh = Math.Min(0.17f, 0.36f * _A / la), lw = lh * la / _A;
                Quad(item.LogoSrv, 7, x0, ly1 - lh, x0 + lw, ly1, 0, fade);
            }
            else Txt(it.Label ?? item?.Title ?? "", Ts.Title, x0, ly1 - 0.085f, 0.085f, fade, 0, maxW: 0.6f);

            // the info line, then the badges
            float my = ly1 + 0.028f;
            if (!string.IsNullOrEmpty(it.ValueText)) Txt(it.ValueText, Ts.Option, x0, my, 0.027f, 0.86f * fade, 0, maxW: 0.6f);
            float cy = my + 0.045f;
            DrawTags(it.Chips, x0, cy, 0.04f, fade, 0.62f);   // the same tags as in the library's head

            // the buttons: the first is the white Play pill, the others glass pills
            float by = cy + 0.07f, bh = 0.066f, bx = x0, playW = 0;
            for (int k = 0; k < it.Options.Length; k++)
            {
                bool primary = k == 0, here = focus && k == _pageSub;
                string label = it.Options[k], glyph = it.Glyphs != null && k < it.Glyphs.Length ? it.Glyphs[k] : null;
                var t = TextTex(label, Ts.Option); float th = 0.03f, tw = th * t.w / t.h / _A;
                float gh = 0.03f, gw = 0;
                if (!string.IsNullOrEmpty(glyph)) { var g = TextTex(glyph, Ts.Icon); gw = gh * g.w / g.h / _A; }
                float pad = 0.022f, w = pad + (gw > 0 ? gw + 0.01f : 0) + tw + pad;
                if (primary) w = Math.Max(w, 0.17f);
                float d = here ? 0.002f : 0, rad = bh / 2;
                // the convention (LibraryView.Controls.cs): Play always white, ringed when focused; the others white only when focused
                float ink = Btn(bx, by, bx + w, by + bh, rad, primary || here, fade, ring: primary && here, disp: d, dim: primary && focus && !here ? 0.82f : 1);
                float cxx = bx + (w - ((gw > 0 ? gw + 0.01f : 0) + tw)) / 2;
                if (gw > 0) { Txt(glyph, Ts.Icon, cxx, by + (bh - gh) / 2, gh, fade, d, ink, ink, ink); cxx += gw + 0.01f; }
                Txt(label, Ts.Option, cxx, by + (bh - th) / 2, th, fade, d, ink, ink, ink);
                _pageHits.Add((row, k, bx, by, bx + w, by + bh));
                if (primary) playW = w;
                bx += w + 0.012f;
            }

            // watched so far: a thin bar under the Play pill and what is left
            float sy = by + bh + 0.035f;
            if (it.Value > 0.005 && playW > 0)
            {
                float py = by + bh + 0.018f, pw = playW, ph = 0.005f;
                Quad(IntPtr.Zero, 1, x0, py, x0 + pw, py + ph, 0, 0.3f * fade, ph / 2, 1, 1, 1, 1);
                Quad(IntPtr.Zero, 1, x0, py, x0 + pw * (float)Math.Clamp(it.Value, 0, 1), py + ph, 0, fade, ph / 2, 1, 1, 1, 1);
                if (!string.IsNullOrEmpty(it.Caption)) Txt(it.Caption, Ts.Option, x0 + pw + 0.012f, py - 0.008f, 0.021f, 0.7f * fade);
                sy = py + 0.035f;
            }

            // the description: a few lines, as wide as a comfortable reading line
            if (!string.IsNullOrEmpty(it.Text))
            {
                float ph = textW * _A * 230f / 1600f;
                Txt(it.Text, Ts.Para, x0, sy, ph, 0.82f * fade);
            }
        }
    }
}
