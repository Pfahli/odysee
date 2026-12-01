using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using OdySee.Convert.Native;

namespace OdySee.Convert
{
    /// <summary>
    /// The info tags (3D kind, picture, length, year, rating, store, 3D layer, genre …) in one look everywhere: the library's head
    /// (rows, showcase) and a title's page. Each tag is a dark glass pill with an icon and its text. A SteamDB rating gets a small
    /// meter coloured by the score; a store tag gets the store's own program icon (read from the installed launcher, e.g. Steam).
    /// </summary>
    public sealed unsafe partial class LibraryView
    {
        private enum TagKind { Plain, Meter, Store }

        private static readonly Regex Resolution = new(@"^(\d{3,4}p|4K( UHD)?|SD|8K)$", RegexOptions.IgnoreCase);
        private static readonly Regex Year = new(@"^(19|20)\d\d$");
        private static readonly string[] Layers = { "Geo-11", "wiz3D", "VK3D", "OGL3D", "DX12_3D", "StereoCraft", "ReShade", "Native", "Nativ", "Built-in 3D", "3D eingebaut", "AI", "KI", "2D → 3D", "3D Conversion", "Samsung" };
        private static readonly string[] Stores = { "Steam", "Epic", "GOG", "Xbox", "EA", "Ubisoft" };

        /// <summary>The icon (Segoe Fluent Icons) and kind of a tag, from its text.</summary>
        private static (string glyph, TagKind kind) TagLook(string t)
        {
            if (t.StartsWith("SteamDB", StringComparison.OrdinalIgnoreCase)) return (null, TagKind.Meter);
            if (Stores.Any(s => string.Equals(t, s, StringComparison.OrdinalIgnoreCase) || t.StartsWith(s + " ", StringComparison.OrdinalIgnoreCase))) return ("", TagKind.Store);   // "Steam", "Epic Games" …
            if (t.StartsWith("3D ", StringComparison.OrdinalIgnoreCase) || t.Contains("SBS") || t.EndsWith(" TB")) return ("", TagKind.Plain);   // an eye: how the 3D picture is packed
            if (Resolution.IsMatch(t)) return ("", TagKind.Plain);                                        // a screen
            if (t.StartsWith("TMDB", StringComparison.OrdinalIgnoreCase)) return ("", TagKind.Plain);       // a star
            if (Year.IsMatch(t)) return ("", TagKind.Plain);                                              // a calendar
            if (Regex.IsMatch(t, @"^\d+ (h|min|s)\b")) return ("", TagKind.Plain);                        // a clock
            if (t == "CC") return ("", TagKind.Plain);
            if (t.StartsWith("Web video", StringComparison.OrdinalIgnoreCase) || t.StartsWith(Tr("Web video"), StringComparison.OrdinalIgnoreCase)) return ("", TagKind.Plain);
            if (Regex.IsMatch(t, @"^S\d+ E\d+$")) return ("", TagKind.Plain);
            if (Layers.Any(l => t.StartsWith(l, StringComparison.OrdinalIgnoreCase))) return ("", TagKind.Plain);   // layers: how the game comes into 3D
            return ("", TagKind.Plain);                                                                   // a tag: genre and the rest
        }

        private static double? Percent(string t)
        {
            var m = Regex.Match(t, @"(\d+(?:[.,]\d+)?)\s*%");
            return m.Success && double.TryParse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : null;
        }

        /// <summary>The smallest tag on screen, in pixels at 100 % scaling: a small window keeps its tags readable.</summary>
        private const float MinTagPx = 30;

        /// <summary>A tag height (share of the picture height) no smaller than <see cref="MinTagPx"/>.</summary>
        private float TagH(float h) => Math.Max(h, MinTagPx * Dpi / Math.Max(1, _outH));

        /// <summary>Width of the tags on screen at height <paramref name="h"/> (as <see cref="DrawTags"/> draws them, up to <paramref name="maxW"/>).</summary>
        private float MeasureTags(IReadOnlyList<string> tags, float h, float maxW = 10)
        {
            h = TagH(h);
            float x = 0;
            foreach (var t in tags ?? Array.Empty<string>())
            {
                float w = TagWidth(t, h);
                if (x + w > maxW) break;
                x += w + h * 0.22f / _A;
            }
            return Math.Max(0, x - h * 0.22f / _A);
        }

        private float TagWidth(string t, float h)
        {
            var (glyph, kind) = TagLook(t);
            float th = h * 0.56f, pad = h * 0.42f / _A, gap = h * 0.2f / _A;
            var tt = TextTex(t, Ts.Tag); float tw = th * tt.w / tt.h / _A;
            float iw = kind == TagKind.Meter ? h * 0.9f / _A : th * 1.05f / _A;
            return pad + iw + gap + tw + pad;
        }

        /// <summary>Draws the tags from (x, y), each <paramref name="h"/> high, as long as they fit in <paramref name="maxW"/>; returns the width used.</summary>
        private float DrawTags(IReadOnlyList<string> tags, float x, float y, float h, float alpha, float maxW, float disp = 0)
        {
            if (tags == null || alpha <= 0.01f) return 0;
            float hh = TagH(h); h = hh;   // grown to the smallest readable size: downwards (the title or logo above keeps its room)
            float x0 = x;
            foreach (var t in tags)
            {
                if (string.IsNullOrWhiteSpace(t)) continue;
                var (glyph, kind) = TagLook(t);
                float w = TagWidth(t, h);
                if (x + w > x0 + maxW) break;
                float th = h * 0.56f, pad = h * 0.42f / _A, gap = h * 0.2f / _A, r = h / 2;
                // dark glass: readable over bright art and dark backgrounds alike
                Quad(IntPtr.Zero, 1, x, y, x + w, y + h, disp, 0.55f * alpha, r, 0.03f, 0.035f, 0.05f, 1);
                Quad(IntPtr.Zero, 4, x, y, x + w, y + h, disp, 0.7f * alpha, r, 1, 1, 1, 0.16f, g1: 0.0012f);
                float cx = x + pad;
                if (kind == TagKind.Meter)
                {
                    // the SteamDB score as a short bar: red under 50 %, amber under 75 %, green above
                    double p = Percent(t) ?? 0;
                    float mw = h * 0.9f / _A, mh = h * 0.16f, my = y + (h - mh) / 2;
                    var (cr, cg, cb) = p >= 75 ? (0.36f, 0.82f, 0.45f) : p >= 50 ? (0.98f, 0.75f, 0.25f) : (0.95f, 0.36f, 0.33f);
                    Quad(IntPtr.Zero, 1, cx, my, cx + mw, my + mh, disp, 0.3f * alpha, mh / 2, 1, 1, 1, 1);
                    Quad(IntPtr.Zero, 1, cx, my, cx + mw * (float)Math.Clamp(p / 100, 0.04, 1), my + mh, disp, alpha, mh / 2, cr, cg, cb, 1);
                    cx += mw + gap;
                }
                else
                {
                    float iw = th * 1.05f / _A, ih = th * 1.05f;
                    var icon = kind == TagKind.Store ? StoreIcon(t) : default;
                    if (icon.srv != IntPtr.Zero) Quad(icon.srv, 7, cx, y + (h - ih) / 2, cx + iw, y + (h + ih) / 2, disp, alpha);
                    else
                    {
                        var gt = TextTex(glyph, Ts.Icon); float gw = th * gt.w / gt.h / _A;
                        Txt(glyph, Ts.Icon, cx + (iw - gw) / 2, y + (h - th) / 2, th, 0.85f * alpha, disp);
                    }
                    cx += iw + gap;
                }
                Txt(t, Ts.Tag, cx, y + (h - th) / 2, th, 0.95f * alpha, disp);
                x += w + h * 0.22f / _A;
            }
            return x - x0;
        }

        // ---------------------------------------------------------------- store icons (from the installed launcher)
        private readonly Dictionary<string, (IntPtr srv, int w, int h)> _storeIcons = new(StringComparer.OrdinalIgnoreCase);

        private (IntPtr srv, int w, int h) StoreIcon(string store)
        {
            store = store.Split(' ')[0];
            if (_storeIcons.TryGetValue(store, out var c)) return c;
            (IntPtr, int, int) r = default;
            try
            {
                string exe = StoreExe(store);
                if (exe != null && IconBgra(exe, 64) is { } px) r = (Srv(64, 64, px, out _), 64, 64);
            }
            catch { }
            _storeIcons[store] = r;
            return r;
        }

        private void ReleaseStoreIcons() { foreach (var v in _storeIcons.Values) D3D.Release(v.srv); _storeIcons.Clear(); }

        /// <summary>The store's launcher program on this PC (its icon is the store's sign), or null.</summary>
        private static string StoreExe(string store)
        {
            static string Reg(string key, string name, bool machine = false)
            {
                try { using var k = (machine ? Microsoft.Win32.Registry.LocalMachine : Microsoft.Win32.Registry.CurrentUser).OpenSubKey(key); return k?.GetValue(name) as string; } catch { return null; }
            }
            string p = store.ToLowerInvariant() switch
            {
                "steam" => Reg(@"Software\Valve\Steam", "SteamExe")?.Replace('/', '\\'),
                "epic" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe"),
                "gog" => Reg(@"SOFTWARE\WOW6432Node\GOG.com\GalaxyClient\paths", "client", true) is string d ? Path.Combine(d, "GalaxyClient.exe") : null,
                _ => null,
            };
            return p != null && File.Exists(p) ? p : null;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint PrivateExtractIconsW(string file, int index, int cx, int cy, IntPtr[] icons, IntPtr[] ids, uint n, uint flags);
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int cx, int cy, uint step, IntPtr brush, uint flags);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }

        /// <summary>An exe's icon as BGRA with straight alpha (top row first), or null.</summary>
        private static byte[] IconBgra(string exe, int size)
        {
            var icons = new IntPtr[1]; var ids = new IntPtr[1];
            if (PrivateExtractIconsW(exe, 0, size, size, icons, ids, 1, 0) == 0 || icons[0] == IntPtr.Zero) return null;
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero), bmp = IntPtr.Zero;
            try
            {
                var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = size, biHeight = -size, biPlanes = 1, biBitCount = 32 };
                bmp = CreateDIBSection(dc, ref bi, 0, out IntPtr bits, IntPtr.Zero, 0);
                if (bmp == IntPtr.Zero) return null;
                var old = SelectObject(dc, bmp);
                DrawIconEx(dc, 0, 0, icons[0], size, size, 0, IntPtr.Zero, 3 /* DI_NORMAL */);
                SelectObject(dc, old);
                var px = new byte[size * size * 4];
                Marshal.Copy(bits, px, 0, px.Length);
                // DrawIconEx leaves premultiplied colour: back to straight alpha for the logo shader
                for (int i = 0; i < px.Length; i += 4)
                {
                    int a = px[i + 3];
                    if (a > 0 && a < 255) { px[i] = (byte)Math.Min(255, px[i] * 255 / a); px[i + 1] = (byte)Math.Min(255, px[i + 1] * 255 / a); px[i + 2] = (byte)Math.Min(255, px[i + 2] * 255 / a); }
                }
                return px;
            }
            finally { if (bmp != IntPtr.Zero) DeleteObject(bmp); DeleteDC(dc); DestroyIcon(icons[0]); }
        }
    }
}
