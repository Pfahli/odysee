namespace OdySee.Convert
{
    /// <summary>A button in the view's lower right corner (e.g. reload the games, add a game by hand).</summary>
    public sealed record CornerButton(string Id, string Glyph, string Label);

    /// <summary>
    /// Buttons at the bottom right for the section on show, given by the host (<see cref="CornerButtons"/>): Games has "Reload"
    /// and "Add game", Movies "Reload" and "Add folder". A click raises <see cref="CornerAction"/> with the button's id. They sit
    /// above the status pill while it shows and are hidden while the menu or a page is open.
    /// </summary>
    public sealed unsafe partial class LibraryView
    {
        /// <summary>The buttons for a section id (called on the view's thread; return null or none for no buttons).</summary>
        public Func<string, IReadOnlyList<CornerButton>> CornerButtons;
        /// <summary>A corner button was clicked: its id.</summary>
        public event Action<string> CornerAction;

        private readonly List<(string id, float x0, float y0, float x1, float y1)> _cornerHits = new();

        private void DrawCorner()
        {
            _cornerHits.Clear();
            if (_menuOpen || PageOpen || CornerButtons == null) return;
            IReadOnlyList<CornerButton> buttons;
            try { buttons = CornerButtons(_opt.Section); } catch { return; }
            if (buttons == null || buttons.Count == 0) return;
            float th = 0.022f, padX = 0.013f, padY = 0.013f, ph = th + 2 * padY, gap = 0.008f;
            float y1 = 1 - 0.03f;
            if (!string.IsNullOrEmpty(StatusText)) y1 -= th + 2 * 0.012f + 0.006f + 0.012f;   // above the status pill
            float y0 = y1 - ph, x1 = 1 - 0.02f;
            for (int i = buttons.Count - 1; i >= 0; i--)   // right to left: the last button sits in the corner
            {
                var b = buttons[i];
                var t = TextTex(b.Label, Ts.Option);
                var g = TextTex(b.Glyph, Ts.Icon);
                float tw = th * t.w / t.h / _A, gh = th * 0.9f, gw = gh * g.w / g.h / _A, pw = padX + gw + 0.008f + tw + padX, x0 = x1 - pw;
                bool hover = Over((x0, y0, x1, y1));
                float ink = Btn(x0, y0, x1, y1, ph / 2, hover, 1);   // the convention (LibraryView.Controls.cs)
                Txt(b.Glyph, Ts.Icon, x0 + padX, y0 + (ph - gh) / 2, gh, 1, 0, ink, ink, ink);
                Txt(b.Label, Ts.Option, x0 + padX + gw + 0.008f, y0 + padY, th, 1, 0, ink, ink, ink);
                _cornerHits.Add((b.Id, x0, y0, x1, y1));
                x1 = x0 - gap;
            }
        }

        /// <summary>A click on a corner button. True when taken.</summary>
        private bool CornerClick(int x, int y)
        {
            float u = x / (float)_outW, v = y / (float)_outH;
            foreach (var h in _cornerHits)
                if (u >= h.x0 && u <= h.x1 && v >= h.y0 && v <= h.y1) { try { CornerAction?.Invoke(h.id); } catch { } return true; }
            return false;
        }

        private bool OverCorner(float u, float v)
        {
            foreach (var h in _cornerHits) if (u >= h.x0 && u <= h.x1 && v >= h.y0 && v <= h.y1) return true;
            return false;
        }
    }
}
