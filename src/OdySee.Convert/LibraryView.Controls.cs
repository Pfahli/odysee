namespace OdySee.Convert
{
    /// <summary>
    /// One convention for every control in the 3D view:
    /// <list type="bullet">
    /// <item>A button (pill, round or tile) is dark glass with a fine light border and white type/icon.</item>
    /// <item>Focused, hovered or chosen: white fill with dark type. Focus on something already chosen adds a white ring.</item>
    /// <item>The page's main action (Play) is always white; when another button has the focus it steps back a little.</item>
    /// <item>Blue is only for the state of a value: a switch that is on, a slider's fill, progress bars.</item>
    /// <item>Tags (LibraryView.Tags.cs) are dark glass too, smaller and not clickable.</item>
    /// <item>The window's own caption buttons (minimise, maximise, close) stay like Windows'.</item>
    /// </list>
    /// </summary>
    public sealed unsafe partial class LibraryView
    {
        /// <summary>Draws a button's body by the convention above; returns the ink for its type and icon (dark on white, else white).</summary>
        private float Btn(float x0, float y0, float x1, float y1, float radius, bool lit, float alpha, bool ring = false, float disp = 0, float dim = 1)
        {
            // hover / focus fade in and out (about 0.15 s) instead of switching at once
            float k = Anim("btn" + (int)(x0 * 4000) + ":" + (int)(y0 * 4000) + ":" + (int)(x1 * 4000), lit);
            if (k < 0.999f)
            {
                Quad(IntPtr.Zero, 1, x0, y0, x1, y1, disp, 0.62f * alpha * (1 - k), radius, 0.1f, 0.11f, 0.13f, 1);
                Quad(IntPtr.Zero, 4, x0, y0, x1, y1, disp, 0.8f * alpha * (1 - k), radius, 1, 1, 1, 0.3f, g1: 0.0015f);
            }
            if (k > 0.001f) Quad(IntPtr.Zero, 1, x0, y0, x1, y1, disp, alpha * dim * k, radius, 1, 1, 1, 1);
            if (ring) Quad(IntPtr.Zero, 4, x0 - 0.003f, y0 - 0.005f, x1 + 0.003f, y1 + 0.005f, disp, 0.9f * alpha, radius + 0.005f, 1, 1, 1, 0.9f, g1: 0.002f);
            return 1f + (0.07f - 1f) * k;   // the type goes from white to dark with the fill
        }

        // ---------------------------------------------------------------- small animations
        private float _animDt = 1 / 60f;
        private readonly Dictionary<string, float> _anim = new();

        /// <summary>
        /// A value easing towards 1 (on) or 0 (off) frame by frame, by key; something seen for the first time starts at its target
        /// (no flash when a list scrolls in). <paramref name="speed"/>: higher = faster (12 ≈ 0.2 s).
        /// </summary>
        private float Anim(string key, bool on, float speed = 14f)
        {
            float target = on ? 1 : 0;
            if (!_anim.TryGetValue(key, out float v)) { if (_anim.Count > 2000) _anim.Clear(); _anim[key] = target; return target; }
            v = Approach(v, target, speed, _animDt);
            if (Math.Abs(v - target) < 0.002f) v = target;
            _anim[key] = v;
            return v;
        }

        private static float Ease(float k) { k = Math.Clamp(k, 0, 1); return 1 - (1 - k) * (1 - k) * (1 - k); }   // ease-out cubic

        /// <summary>A round icon button (back, settings, report a bug, info): <paramref name="h"/> high, square on screen.</summary>
        private float RoundBtn(float x0, float y0, float h, string glyph, bool lit, float alpha, float disp = 0)
        {
            float w = h / _A;
            float ink = Btn(x0, y0, x0 + w, y0 + h, h / 2, lit, alpha, disp: disp);
            var t = TextTex(glyph, Ts.Icon); float ih = h * 0.5f, iw = ih * t.w / t.h / _A;
            Txt(glyph, Ts.Icon, x0 + (w - iw) / 2, y0 + (h - ih) / 2, ih, alpha, disp, ink, ink, ink);
            return w;
        }
    }
}
