using System.Runtime.InteropServices;
using OdySee.Convert.Native;

namespace OdySee.Convert
{
    /// <summary>
    /// The controls hint (top right) with button pictures: Kenney's "Input Prompts" (CC0, Assets/Prompts, copied next to the
    /// program as prompts\). The hint text stays the same ("Enter / A: play · Esc / B: back"); each key becomes its icon,
    /// controller buttons while the controller was used last, keyboard keys otherwise.
    /// </summary>
    public sealed unsafe partial class LibraryView
    {
        private const int HintH = 96, HintIcon = 76, HintIconGap = 4, HintTextGap = 12, HintEntryGap = 46;
        private readonly IntPtr[] _hintSrvs = new IntPtr[2];     // [0] keyboard and mouse, [1] controller
        private readonly int[] _hintWs = new int[2];
        private IntPtr _hintSrv => _hintSrvs[_padMode ? 1 : 0];
        private int _hintW => _hintWs[_padMode ? 1 : 0];
        /// <summary>The controller was used last (the hint shows its buttons); keyboard or mouse switch back.</summary>
        private bool _padMode;

        private static string PromptFile(string key) => key.ToUpperInvariant() switch
        {
            "A" or "B" or "X" or "Y" => "xbox_button_color_" + key.ToLowerInvariant() + ".png",
            "DPAD" => "xbox_dpad.png",
            "VIEW" => "xbox_button_view.png",
            "MENU" or "START" => "xbox_button_menu.png",
            "ARROWS" => "keyboard_arrows.png",
            "ENTER" or "RETURN" => "keyboard_enter.png",
            "ESC" or "ESCAPE" => "keyboard_escape.png",
            "W" => "keyboard_w.png",
            "S" => "keyboard_s.png",
            "D" => "keyboard_d.png",
            "M" => "keyboard_m.png",
            "LT" => "xbox_lt.png",
            "RT" => "xbox_rt.png",
            "TAB" => "keyboard_tab.png",
            "I" => "keyboard_i.png",
            _ => null,
        };

        private static bool IsPadKey(string k) => k.ToUpperInvariant() is "A" or "B" or "X" or "Y" or "DPAD" or "VIEW" or "MENU" or "START" or "LB" or "RB" or "LT" or "RT";

        /// <summary>"Enter / A: play · Esc / B: back" into (keys, label); browse goes first, the 3D switch and the menu are added.</summary>
        private List<(List<string> keys, string label)> ParseHint(string hint)
        {
            var list = new List<(List<string>, string)> { (new List<string> { "DPAD", "ARROWS" }, "Navigate") };
            foreach (var part in hint.Split('·', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int c = part.IndexOf(':');
                if (c < 0) continue;
                var keys = part[..c].Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                string label = part[(c + 1)..].Trim();
                if (label.Length > 0) label = char.ToUpperInvariant(label[0]) + label[1..];
                list.Add((keys, label));
            }
            if (!list.Any(e => e.Item1.Contains("D"))) list.Add((new List<string> { "VIEW", "D" }, "3D"));   // the 3D switch, in every view
            if (_opt.ItemPage != null && !_opt.Worlds) list.Add((new List<string> { "Y", "I" }, "Options"));   // the title's page (Y is free while the worlds are off)
            if (_opt.Sections.Any(s => !s.InWindow)) list.Insert(1, (new List<string> { "LT", "RT", "TAB" }, "Sections"));   // Home / Movies / Games
            if (_opt.Sections.Count > 0) list.Add((new List<string> { "MENU", "M" }, "Settings"));
            return list.Select(e => (e.Item1, Tr(e.Item2))).ToList();
        }

        /// <summary>Builds both hint textures (straight alpha: white text, the icons in their colours): keyboard keys, controller buttons.</summary>
        private void BuildHint()
        {
            var entries = ParseHint(_opt.Hint ?? "Enter / A: play   ·   Esc / B: back   ·   S / X: layout");
            for (int mode = 0; mode < 2; mode++)
            {
                bool pad = mode == 1;
                var own = entries.Select(e => { var k = e.keys.Where(x => IsPadKey(x) == pad).ToList(); return (k.Count > 0 ? k : e.keys, e.label); }).ToList();
                D3D.Release(_hintSrvs[mode]);
                (_hintSrvs[mode], _hintWs[mode]) = BuildHint(own);
            }
        }

        private (IntPtr srv, int w) BuildHint(List<(List<string> keys, string label)> entries)
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "prompts");
            var icons = new Dictionary<string, byte[]>();
            foreach (var (keys, _) in entries)
                foreach (var k in keys)
                {
                    string f = PromptFile(k);
                    if (f == null || icons.ContainsKey(k)) continue;
                    var img = Png.Load(Path.Combine(dir, f));
                    if (img != null) icons[k] = Png.Resize(img.Value.px, img.Value.w, img.Value.h, HintIcon, HintIcon);
                }
            // layout: measure the labels; a key without an icon is written as text
            var layout = new List<(int x, string key, string text)>();
            int x = 0;
            Gdi.Render(1, 1, dc =>
            {
                var f = Gdi.Font(44, 500, Gdi.Label); Gdi.Select(dc, f); Gdi.Tracking(dc, 1);
                foreach (var (keys, label) in entries)
                {
                    bool any = false;
                    foreach (var k in keys)
                        if (icons.ContainsKey(k)) { layout.Add((x, k, null)); x += HintIcon + HintIconGap; any = true; }
                    if (!any) { string t = string.Join(" / ", keys); layout.Add((x, null, t)); x += Gdi.Measure(dc, t) + t.Length + HintIconGap; }
                    x += HintTextGap - HintIconGap;
                    layout.Add((x, null, label)); x += Gdi.Measure(dc, label) + label.Length + HintEntryGap;
                }
                Gdi.Delete(f);
            });
            int w = Math.Max(1, x - HintEntryGap);
            var cov = Gdi.Render(w, HintH, dc =>
            {
                var f = Gdi.Font(44, 500, Gdi.Label); Gdi.Select(dc, f); Gdi.Tracking(dc, 1);
                foreach (var (lx, key, text) in layout) if (text != null) Gdi.Text(dc, text, lx, 0, w - lx, HintH, 0x4 | 0x20);
                Gdi.Delete(f);
            });
            var px = new byte[w * HintH * 4];
            for (int i = 0; i < w * HintH; i++) { px[i * 4] = px[i * 4 + 1] = px[i * 4 + 2] = 255; px[i * 4 + 3] = cov[i * 4 + 1]; }
            int iy = (HintH - HintIcon) / 2;
            foreach (var (lx, key, _) in layout)
            {
                if (key == null) continue;
                var ic = icons[key];
                for (int y = 0; y < HintIcon; y++)
                    for (int xx = 0; xx < HintIcon && lx + xx < w; xx++)
                    {
                        int s = (y * HintIcon + xx) * 4, d = ((iy + y) * w + lx + xx) * 4;
                        px[d] = ic[s]; px[d + 1] = ic[s + 1]; px[d + 2] = ic[s + 2]; px[d + 3] = ic[s + 3];
                    }
            }
            return (Srv((uint)w, HintH, px, out _), w);
        }

        private void ReleaseHint() { for (int i = 0; i < 2; i++) { D3D.Release(_hintSrvs[i]); _hintSrvs[i] = IntPtr.Zero; } }

        // ---------------------------------------------------------------- the shortcuts behind an info button
        private bool _hintOpen;
        private double _hintToggledAt = -10;
        private IntPtr _infoSrv;
        private (float x0, float y0, float x1, float y1) _infoRect;

        private void ToggleHints() { _hintOpen = !_hintOpen; _hintToggledAt = _clock.Elapsed.TotalSeconds; }

        private bool HitInfo(int x, int y)
        {
            float u = x / (float)_outW, v = y / (float)_outH; var r = _infoRect;
            return u >= r.x0 && u <= r.x1 && v >= r.y0 && v <= r.y1;
        }

        /// <summary>
        /// At the top right a round info button; clicked (or F1) the shortcut row unfolds to its left, clicked again it folds away.
        /// The 3D switch sits left of whatever is shown.
        /// </summary>
        private void DrawHint()
        {
            if (_hintSrv == IntPtr.Zero) return;
            float h = 0.036f, y0 = 0.033f + TopInset;
            float px = h * 0.45f / _A, py = h * 0.22f, ph = h + 2 * py;      // a faint dark pill so it reads on bright key art
            // the info button
            if (_infoSrv == IntPtr.Zero)
            {
                var cov = Gdi.Render(HintH, HintH, dc => { var f = Gdi.Font(52, 400, "Segoe Fluent Icons"); Gdi.Select(dc, f); Gdi.Text(dc, "\uE946", 0, 0, HintH, HintH, 0x1 | 0x4 | 0x20); Gdi.Delete(f); });
                var t = new byte[HintH * HintH * 4];
                for (int i = 0; i < HintH * HintH; i++) { t[i * 4] = t[i * 4 + 1] = t[i * 4 + 2] = 255; t[i * 4 + 3] = cov[i * 4 + 1]; }
                _infoSrv = Srv(HintH, HintH, t, out _);
            }
            float bw = ph / _A, bx1 = 1 - Margin + px + 12f * Dpi / Math.Max(1, _outW), bx0 = bx1 - bw;   // 12 px further right (the 3D switch beside it follows)
            bool hover = _inside && _mouseX / (float)_outW >= bx0 && _mouseX / (float)_outW <= bx1 && _mouseY / (float)_outH >= y0 - py && _mouseY / (float)_outH <= y0 - py + ph;
            Glass(bx0, y0 - py, bx0 + ph / _A, y0 - py + ph, ph / 2);   // frosted glass behind the round button, like the 3D switch
            RoundBtn(bx0, y0 - py, ph, "", hover || _hintOpen, 1);   // info: a round button by the convention (LibraryView.Controls.cs)
            _infoRect = (bx0, y0 - py, bx1, y0 - py + ph);
            float left = bx0;
            // the shortcut row, unfolding to the left (fades in and out)
            float k = (float)Math.Clamp((_clock.Elapsed.TotalSeconds - _hintToggledAt) / 0.16, 0, 1); k = k * k * (3 - 2 * k);
            float open = _hintOpen ? k : 1 - k;
            if (open > 0.01f)
            {
                float w = h * _hintW / HintH / _A, x1 = bx0 - 0.008f - px, x0 = x1 - w;
                Btn(x0 - px, y0 - py, x1 + px, y0 + h + py, ph / 2, false, open);   // the shortcut row on the same dark glass
                Quad(_hintSrv, 7, x0, y0, x1, y0 + h, 0, 0.9f * open);
                if (open > 0.5f) left = x0 - px;
            }
            DrawToggle(left - 0.008f, y0 - py, ph);
        }

        // ---------------------------------------------------------------- the 3D switch
        private IntPtr _toggleSrv;
        private (float x0, float y0, float x1, float y1) _toggleRect;
        private double _toggledAt = -10;

        /// <summary>A right click on the 3D switch: the host shows its 3D panel (depth, convergence).</summary>
        public event System.Action DepthPanelRequested;

        /// <summary>3D on or off from the host (the 3D panel); the same as a click on the switch.</summary>
        public void Set3D(bool on) { if (_opt.Flat == on) Toggle3D(); }

        private void Toggle3D()
        {
            _opt.Flat = !_opt.Flat;
            _toggledAt = _clock.Elapsed.TotalSeconds;
            try { ThreeDChanged?.Invoke(!_opt.Flat); } catch { }
        }

        private bool HitToggle(int x, int y)
        {
            float u = x / (float)_outW, v = y / (float)_outH; var r = _toggleRect;
            return u >= r.x0 && u <= r.x1 && v >= r.y0 && v <= r.y1;
        }

        /// <summary>"3D" and a switch, right-aligned to <paramref name="xr"/>; the knob slides when it changes.</summary>
        private void DrawToggle(float xr, float y0, float ph)
        {
            if (_toggleSrv == IntPtr.Zero)
            {
                var cov = Gdi.Render(128, HintH, dc => { var f = Gdi.Font(46, 600, Gdi.Label); Gdi.Select(dc, f); Gdi.Text(dc, "3D", 0, 0, 128, HintH, 0x1 | 0x4 | 0x20); Gdi.Delete(f); });
                var t = new byte[128 * HintH * 4];
                for (int i = 0; i < 128 * HintH; i++) { t[i * 4] = t[i * 4 + 1] = t[i * 4 + 2] = 255; t[i * 4 + 3] = cov[i * 4 + 1]; }
                _toggleSrv = Srv(128, HintH, t, out _);
            }
            float k = (float)Math.Clamp((_clock.Elapsed.TotalSeconds - _toggledAt) / 0.18, 0, 1); k = k * k * (3 - 2 * k);
            float on = _opt.Flat ? 1 - k : k;                                 // 0 = flat, 1 = 3D (animated)
            float th = ph * 0.52f, tw = th * 1.8f / _A, lw = ph * 1.1f / _A, pad = ph * 0.35f / _A;
            float x1 = xr, x0 = x1 - (pad + lw + tw + pad);
            Glass(x0, y0, x1, y0 + ph, ph / 2);                          // frosted glass behind it, like the buttons at the top right
            Btn(x0, y0, x1, y0 + ph, ph / 2, false, 1);                 // a button by the convention; the switch inside shows the state (blue = on)
            Quad(_toggleSrv, 7, x0 + pad * 0.6f, y0 + ph * 0.15f, x0 + pad * 0.6f + lw, y0 + ph * 0.85f, 0, 0.9f);
            float tx0 = x1 - pad - tw, ty0 = y0 + (ph - th) / 2;
            float r = 0.35f + (0.20f - 0.35f) * on, g = 0.35f + (0.62f - 0.35f) * on, b = 0.38f + (1f - 0.38f) * on;
            Quad(IntPtr.Zero, 1, tx0, ty0, tx0 + tw, ty0 + th, 0, 0.95f, th / 2, r, g, b, 1);
            float kd = th * 0.78f, kw = kd / _A, kx = tx0 + (th - kd) / 2 / _A + (tw - th / _A) * on, ky = ty0 + (th - kd) / 2;
            Quad(IntPtr.Zero, 1, kx, ky, kx + kw, ky + kd, 0, 1, kd / 2, 1, 1, 1, 1);
            _toggleRect = (x0, y0, x1, y0 + ph);
        }
    }

    /// <summary>PNG files to straight-alpha BGRA through GDI+ (no extra library).</summary>
    internal static unsafe class Png
    {
        [StructLayout(LayoutKind.Sequential)] private struct StartupInput { public uint Version; public IntPtr Callback; public int NoThread, NoCodecs; }
        [StructLayout(LayoutKind.Sequential)] private struct Rect { public int X, Y, W, H; }
        [StructLayout(LayoutKind.Sequential)] private struct BitmapData { public uint Width, Height; public int Stride, Format; public IntPtr Scan0, Reserved; }
        [DllImport("gdiplus.dll")] private static extern int GdiplusStartup(out IntPtr token, ref StartupInput input, IntPtr output);
        [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] private static extern int GdipCreateBitmapFromFile(string file, out IntPtr bmp);
        [DllImport("gdiplus.dll")] private static extern int GdipGetImageWidth(IntPtr img, out uint w);
        [DllImport("gdiplus.dll")] private static extern int GdipGetImageHeight(IntPtr img, out uint h);
        [DllImport("gdiplus.dll")] private static extern int GdipBitmapLockBits(IntPtr bmp, ref Rect r, uint flags, int format, ref BitmapData data);
        [DllImport("gdiplus.dll")] private static extern int GdipBitmapUnlockBits(IntPtr bmp, ref BitmapData data);
        [DllImport("gdiplus.dll")] private static extern int GdipDisposeImage(IntPtr img);
        private static IntPtr _token;

        public static (byte[] px, int w, int h)? Load(string file)
        {
            if (!File.Exists(file)) return null;
            if (_token == IntPtr.Zero) { var si = new StartupInput { Version = 1 }; if (GdiplusStartup(out _token, ref si, IntPtr.Zero) != 0) return null; }
            if (GdipCreateBitmapFromFile(file, out var bmp) != 0) return null;
            try
            {
                GdipGetImageWidth(bmp, out uint w); GdipGetImageHeight(bmp, out uint h);
                var r = new Rect { W = (int)w, H = (int)h }; var d = new BitmapData();
                if (GdipBitmapLockBits(bmp, ref r, 1 /* read */, 0x26200A /* 32bpp ARGB, straight */, ref d) != 0) return null;
                var px = new byte[w * h * 4];
                for (int y = 0; y < h; y++) Marshal.Copy(d.Scan0 + y * d.Stride, px, (int)(y * w * 4), (int)w * 4);
                GdipBitmapUnlockBits(bmp, ref d);
                return (px, (int)w, (int)h);
            }
            finally { GdipDisposeImage(bmp); }
        }

        /// <summary>Area-average resize of straight-alpha BGRA (colour weighted by alpha, so edges keep their colour).</summary>
        public static byte[] Resize(byte[] s, int w, int h, int dw, int dh)
        {
            var o = new byte[dw * dh * 4];
            for (int y = 0; y < dh; y++)
                for (int x = 0; x < dw; x++)
                {
                    float x0 = x * (float)w / dw, x1 = (x + 1) * (float)w / dw, y0 = y * (float)h / dh, y1 = (y + 1) * (float)h / dh;
                    double b = 0, g = 0, r = 0, a = 0, n = 0;
                    for (int sy = (int)y0; sy < Math.Min(h, (int)Math.Ceiling(y1)); sy++)
                    {
                        float wy = Math.Min(y1, sy + 1) - Math.Max(y0, sy);
                        for (int sx = (int)x0; sx < Math.Min(w, (int)Math.Ceiling(x1)); sx++)
                        {
                            float wt = wy * (Math.Min(x1, sx + 1) - Math.Max(x0, sx));
                            int i = (sy * w + sx) * 4; float al = s[i + 3] / 255f * wt;
                            b += s[i] * al; g += s[i + 1] * al; r += s[i + 2] * al; a += al; n += wt;
                        }
                    }
                    int q = (y * dw + x) * 4;
                    if (a > 0) { o[q] = (byte)(b / a + 0.5); o[q + 1] = (byte)(g / a + 0.5); o[q + 2] = (byte)(r / a + 0.5); }
                    o[q + 3] = (byte)Math.Clamp(a / n * 255 + 0.5, 0, 255);
                }
            return o;
        }
    }
}
