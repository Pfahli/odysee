// Depth model benchmark against MPI Sintel ground truth (docs/11-2d-to-3d.md, "Accuracy").
// usage: OdySee.DepthBench <sintel root with training/clean + training/depth> <output dir> [model ids…]   (SHEET=1: comparison image only)
// Metrics: per-frame least-squares scale+shift alignment in disparity, GT capped at its 98th percentile per frame, predicted
// depth clamped to the GT range; AbsRel, δ<1.25; flicker = frame-to-frame change not in the GT (one alignment per scene).
using System.Drawing; using System.Drawing.Imaging; using OdySee.Convert;
// Sintel ground-truth evaluation: affine-invariant disparity alignment (least squares), depth cap 70 m.
string root = args[0]; string outDir = args[1]; var only = args.Skip(2).ToHashSet();
string[] scenes = { "alley_1", "mountain_1" };
float MaxD = 70f; // replaced per frame by the 98th percentile of the ground truth
var models = DepthModelCatalog.Find().Where(m => m.Available && (only.Count == 0 || only.Contains(m.Id))).ToList();
var configs = new List<(DepthModelInfo m, int h)>();
foreach (var m in models) { if (m.FixedWidth > 0) configs.Add((m, 0)); else { configs.Add((m, 294)); if (m.Id == "da-v2-small") configs.Add((m, 518)); } }
float[] ReadDpt(string f, out int w, out int h) { using var br = new BinaryReader(File.OpenRead(f)); br.ReadSingle(); w = br.ReadInt32(); h = br.ReadInt32(); var d = new float[w * h]; for (int i = 0; i < d.Length; i++) d[i] = br.ReadSingle(); return d; }
byte[] LoadRgba(string f, int w, int h) { using var src = new Bitmap(f); using var b = new Bitmap(w, h, PixelFormat.Format32bppArgb); using (var g = Graphics.FromImage(b)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear; g.DrawImage(src, 0, 0, w, h); }
  var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb); var px = new byte[w * h * 4]; System.Runtime.InteropServices.Marshal.Copy(d.Scan0, px, 0, px.Length); b.UnlockBits(d);
  for (int i = 0; i < px.Length; i += 4) { (px[i], px[i + 2]) = (px[i + 2], px[i]); } return px; } // BGRA → RGBA
Console.WriteLine($"{"model",-34} {"input",-9} {"AbsRel",7} {"δ<1.25",7} {"flicker",8} {"ms/frame",9}");
var vis = new Dictionary<string, float[]>(); var visDim = new Dictionary<string, (int w, int h)>(); bool sheetOnly = Environment.GetEnvironmentVariable("SHEET") == "1"; int visW = 0, visH = 0;
foreach (var (m, hq) in configs)
{
    int W0 = hq == 0 ? m.FixedWidth : (int)Math.Round(hq * 1024.0 / 436 / 14) * 14;
    using var eng = new DepthEngine(m, W0, hq == 0 ? m.FixedHeight : hq) { RawOutput = true, SceneCutThreshold = 0 };
    int W = eng.Width, H = eng.Height;
    double absRel = 0, d1 = 0, flick = 0, ms = 0; int nf = 0, nfl = 0; var perScene = new List<string>();
    foreach (var sc in scenes)
    {
        eng.ResetTemporal(); double sAr = 0, sD1 = 0; int sN = 0;
        var frames = Directory.GetFiles(Path.Combine(root, "training", "clean", sc), "*.png").OrderBy(x => x).ToArray();
        if (sheetOnly) { if (sc != "alley_1") continue; frames = frames.Take(21).ToArray(); }
        var preds = new List<float[]>(); var gts = new List<float[]>();
        for (int fi = 0; fi < frames.Length; fi++)
        {
            var rgba = LoadRgba(frames[fi], W, H); var p = new float[W * H];
            eng.Run(rgba, W * 4, p); if (fi > 2) ms += eng.LastMs;
            var gtFull = ReadDpt(Path.Combine(root, "training", "depth", sc, Path.GetFileNameWithoutExtension(frames[fi]) + ".dpt"), out int gw, out int gh);
            var gt = new float[W * H];
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) gt[y * W + x] = gtFull[Math.Min(gh - 1, (int)((y + 0.5) * gh / H)) * gw + Math.Min(gw - 1, (int)((x + 0.5) * gw / W))];
            { var srt = gt.Where(v => v > 0 && float.IsFinite(v)).OrderBy(v => v).ToArray(); float cap = srt[(int)(srt.Length * 0.98)]; for (int i = 0; i < gt.Length; i++) if (gt[i] > cap) gt[i] = 0; }
            preds.Add(p); gts.Add(gt);
            if (sc == "alley_1" && fi == 20) { var c = new float[W * H]; Array.Copy(p, c, c.Length); vis[$"{m.Id}@{H}"] = c; visDim[$"{m.Id}@{H}"] = (W, H); if (!visDim.ContainsKey("GT")) visDim["GT"] = (W, H); if (visW == 0) { visW = W; visH = H; } if (!vis.ContainsKey("GT")) { vis["GT"] = gt; visDim["GT"] = (W, H); } }
        }
        // per-frame alignment → AbsRel, δ1
        (double s, double t) Fit(IEnumerable<(float p, float g)> pairs) { double sp = 0, sg = 0, spp = 0, spg = 0; long n = 0; foreach (var (p, g) in pairs) { sp += p; sg += g; spp += p * p; spg += p * g; n++; } double den = n * spp - sp * sp; double s = Math.Abs(den) < 1e-12 ? 0 : (n * spg - sp * sg) / den; return (s, (sg - s * sp) / Math.Max(1, n)); }
        IEnumerable<(float, float)> Valid(float[] p, float[] g) { for (int i = 0; i < p.Length; i++) if (g[i] > 0 && float.IsFinite(p[i])) yield return (p[i], 1f / g[i]); }
        for (int k = 0; k < preds.Count; k++)
        {
            var (s, t) = Fit(Valid(preds[k], gts[k])); double ar = 0, a1 = 0; long n = 0; float gmin = gts[k].Where(v => v > 0).Min(), gmax = gts[k].Max();
            foreach (var (p, gd) in Valid(preds[k], gts[k])) { double a = s * p + t; double dp = a > 0 ? Math.Clamp(1 / a, gmin, gmax) : gmax, dg = 1 / gd; ar += Math.Abs(dp - dg) / dg; a1 += Math.Max(dp / dg, dg / dp) < 1.25 ? 1 : 0; n++; }
            absRel += ar / n; d1 += a1 / n; nf++; sAr += ar / n; sD1 += a1 / n; sN++;
        }
        perScene.Add($"{sc}: {sAr / sN:0.000}/{100 * sD1 / sN:0.0}%");
        // per-sequence alignment → flicker: frame-to-frame change not explained by the ground truth (% of mean GT disparity)
        var (S2, T2) = Fit(Enumerable.Range(0, preds.Count).SelectMany(k => Valid(preds[k], gts[k])));
        for (int k = 1; k < preds.Count; k++)
        {
            double e = 0, mg = 0; long n = 0; var p0 = preds[k - 1]; var p1 = preds[k]; var g0 = gts[k - 1]; var g1 = gts[k];
            for (int i = 0; i < p1.Length; i++) { if (!(g0[i] > 0 && g1[i] > 0)) continue; double dp = S2 * (p1[i] - p0[i]); double dg = 1 / g1[i] - 1 / g0[i]; e += Math.Abs(dp - dg); mg += 1 / g1[i]; n++; }
            if (n > 0) { flick += e / mg; nfl++; }
        }
    }
    if (!sheetOnly) Console.WriteLine($"{m.Name,-34} {W + "x" + H,-9} {absRel / nf,7:0.000} {100 * d1 / nf,6:0.0}% {100 * flick / nfl,7:0.00}% {ms / (nf - 3 * scenes.Length),8:0.0}   {string.Join("  ", perScene)}");
}
// visual: GT and each model's prediction for alley_1 frame 21 (normalised per image, near = bright)
int cols = 4, rows = (vis.Count + cols - 1) / cols, tw = 512, th = (int)(tw * 436.0 / 1024);
using var sheet = new Bitmap(cols * tw, rows * (th + 22)); using var gfx = Graphics.FromImage(sheet); gfx.Clear(Color.Black);
int idx = 0;
foreach (var (name, arr) in new[] { ("GT", vis["GT"].Select(g => g > 0 ? 1f / g : 0f).ToArray()) }.Concat(vis.Where(v => v.Key != "GT").Select(v => (v.Key, v.Value))))
{
    var (w, h) = visDim[name];
    var sorted = arr.Where(float.IsFinite).OrderBy(v => v).ToArray(); float lo = sorted[sorted.Length / 50], hi = sorted[sorted.Length - 1 - sorted.Length / 50];
    using var bm = new Bitmap(w, h);
    for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int v = (int)Math.Clamp(255 * (arr[y * w + x] - lo) / Math.Max(1e-6, hi - lo), 0, 255); bm.SetPixel(x, y, Color.FromArgb(v, v, v)); }
    int cx = idx % cols * tw, cy = idx / cols * (th + 22); gfx.DrawImage(bm, cx, cy + 22, tw, th); gfx.DrawString(name, new Font("Segoe UI", 11), Brushes.White, cx + 4, cy + 2); idx++;
}
sheet.Save(Path.Combine(outDir, "sintel-depth-compare.png"));
Console.WriteLine("saved comparison sheet");
