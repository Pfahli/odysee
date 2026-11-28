using System.Security.Cryptography;

namespace OdySee.Convert
{
    /// <summary>
    /// Depth maps for still backdrops (game art, film backdrops) in the 3D library: the depth AI runs once per picture and the
    /// result is cached on disk (%LOCALAPPDATA%\OdySee\cache\depth), so the library opens instantly the next time.
    /// One engine, used by one picture at a time.
    /// </summary>
    public sealed class BackdropDepth : IDisposable
    {
        private readonly DepthModelInfo _model;
        private readonly object _gate = new();
        private DepthEngine _engine;
        private int _ew, _eh;
        private static string CacheDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "cache", "depth");
        public string Error { get; private set; }

        public BackdropDepth(DepthModelInfo model) { _model = model; }

        /// <summary>The first available depth model, or null.</summary>
        public static BackdropDepth TryCreate()
        {
            var m = DepthModelCatalog.Find().FirstOrDefault(x => x.Available && x.Kind == DepthModelKind.Single);
            return m == null ? null : new BackdropDepth(m);
        }

        /// <summary>Depth of a BGRA picture as bytes (255 = near), smoothed for clean edges; at the model's resolution.</summary>
        public (byte[] d, int w, int h)? Run(byte[] bgra, int w, int h)
        {
            if (bgra == null || w <= 0 || h <= 0) return null;
            string key = Key(bgra, w, h), file = Path.Combine(CacheDir, key + ".depth");
            try
            {
                if (File.Exists(file))
                {
                    var b = File.ReadAllBytes(file);
                    int cw = BitConverter.ToInt32(b, 0), ch = BitConverter.ToInt32(b, 4);
                    if (b.Length == 8 + cw * ch) return (b[8..], cw, ch);
                }
            }
            catch { }
            lock (_gate)
            {
                try
                {
                    // dynamic models: about 392 px high, the width follows the picture (multiples of 14)
                    int mh = 392, mw = Math.Clamp((int)Math.Round(mh * (double)w / h / 14.0) * 14, 14, 1400);
                    if (_engine == null || (_model.FixedWidth == 0 && (_ew != mw || _eh != mh)))
                    {
                        _engine?.Dispose();
                        _engine = new DepthEngine(_model, mw, mh) { SceneCutThreshold = 0 };
                        _ew = mw; _eh = mh;
                    }
                    int ew = _engine.Width, eh = _engine.Height;
                    var rgba = Resize(bgra, w, h, ew, eh);
                    var depth = new float[ew * eh];
                    _engine.ResetTemporal();                          // a fresh range for every picture
                    _engine.Run(rgba, ew * 4, depth);
                    Blur(depth, ew, eh, 2); Blur(depth, ew, eh, 2);
                    var d = new byte[ew * eh];
                    for (int i = 0; i < d.Length; i++) d[i] = (byte)Math.Clamp((int)(depth[i] * 255 + 0.5f), 0, 255);
                    try
                    {
                        Directory.CreateDirectory(CacheDir);
                        var o = new byte[8 + d.Length];
                        BitConverter.GetBytes(ew).CopyTo(o, 0); BitConverter.GetBytes(eh).CopyTo(o, 4); d.CopyTo(o, 8);
                        File.WriteAllBytes(file, o);
                    }
                    catch { }
                    return (d, ew, eh);
                }
                catch (Exception ex) { Error = ex.Message; return null; }
            }
        }

        private string Key(byte[] bgra, int w, int h)
        {
            var hash = SHA1.HashData(bgra);
            return _model.Id + "-" + w + "x" + h + "-" + System.Convert.ToHexString(hash, 0, 10).ToLowerInvariant();
        }

        /// <summary>BGRA (w×h) to RGBA (dw×dh), bilinear.</summary>
        private static byte[] Resize(byte[] s, int w, int h, int dw, int dh)
        {
            var o = new byte[dw * dh * 4];
            Parallel.For(0, dh, y =>
            {
                float fy = Math.Clamp((y + 0.5f) * h / dh - 0.5f, 0, h - 1); int y0 = (int)fy, y1 = Math.Min(h - 1, y0 + 1); float ty = fy - y0;
                for (int x = 0; x < dw; x++)
                {
                    float fx = Math.Clamp((x + 0.5f) * w / dw - 0.5f, 0, w - 1); int x0 = (int)fx, x1 = Math.Min(w - 1, x0 + 1); float tx = fx - x0;
                    int a = (y0 * w + x0) * 4, b = (y0 * w + x1) * 4, c = (y1 * w + x0) * 4, d = (y1 * w + x1) * 4, q = (y * dw + x) * 4;
                    for (int k = 0; k < 3; k++)
                    {
                        float v = (s[a + k] * (1 - tx) + s[b + k] * tx) * (1 - ty) + (s[c + k] * (1 - tx) + s[d + k] * tx) * ty;
                        o[q + 2 - k] = (byte)(v + 0.5f);              // B G R -> R G B
                    }
                    o[q + 3] = 255;
                }
            });
            return o;
        }

        /// <summary>Separable box blur (softens depth edges so the shifted picture does not tear).</summary>
        private static void Blur(float[] d, int w, int h, int r)
        {
            var t = new float[d.Length];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++) { float s = 0; int n = 0; for (int k = -r; k <= r; k++) { int xx = x + k; if (xx < 0 || xx >= w) continue; s += d[y * w + xx]; n++; } t[y * w + x] = s / n; }
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++) { float s = 0; int n = 0; for (int k = -r; k <= r; k++) { int yy = y + k; if (yy < 0 || yy >= h) continue; s += t[yy * w + x]; n++; } d[y * w + x] = s / n; }
        }

        public void Dispose() { lock (_gate) { _engine?.Dispose(); _engine = null; } }
    }
}
