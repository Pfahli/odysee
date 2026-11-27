using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using OdySee.Camera;

namespace OdySee.Hands.Onnx
{
    /// <summary>
    /// Two-stage MediaPipe hand pipeline on ONNX Runtime (DirectML GPU, CPU fallback):
    ///  1. palm detector (192×192, 2016 SSD anchors) finds palms in the letterboxed image;
    ///  2. a rotated square ROI around each palm is sampled to 224×224 and the landmark model returns 21 joints.
    /// While a hand is tracked, the next ROI comes from the previous landmarks and the palm detector is skipped.
    /// For a stereo side-by-side frame (Odyssey: 1280×480) only the left eye is analysed; landmarks are normalised to it.
    /// </summary>
    public sealed class MediaPipeHandSource : IHandLandmarkSource
    {
        public const string PalmModelFile = "palm_detection_mediapipe_2023feb.onnx";
        public const string LandmarkModelFile = "handpose_estimation_mediapipe_2023feb.onnx";
        private const int PalmSize = 192, LmSize = 224;

        private readonly InferenceSession _palm, _lm;
        private readonly string _palmIn, _lmIn;
        private readonly string[] _palmOut, _lmOut;
        private readonly RunOptions _run = new RunOptions();
        private readonly float[] _anchors; // (cx, cy) pairs, normalised
        private readonly float[] _palmBuf = new float[PalmSize * PalmSize * 3];
        private readonly float[] _lmBuf = new float[LmSize * LmSize * 3];
        private readonly List<Roi> _tracked = new List<Roi>();

        public string Name { get; }
        public bool IsReady => _palm != null;
        public string NotReadyReason { get; }
        public bool UsingGpu { get; }
        public int MaxHands { get; set; } = 2;
        public float PalmScoreThreshold { get; set; } = 0.6f;
        public float PresenceThreshold { get; set; } = 0.5f;
        /// <summary>Last inference time in milliseconds (palm + landmarks).</summary>
        public double LastMs { get; private set; }
        public bool LastUsedPalmDetector { get; private set; }

        private struct Roi { public float Cx, Cy, Side, Angle; }

        static MediaPipeHandSource()
        {
            // HintPath references (no NuGet restore) are copied next to the app but not always listed in its deps.json,
            // so resolve the runtime's managed dependencies from the app folder ourselves.
            System.Runtime.Loader.AssemblyLoadContext.Default.Resolving += (ctx, name) =>
            {
                string p = Path.Combine(AppContext.BaseDirectory, name.Name + ".dll");
                return File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null;
            };
        }

        public MediaPipeHandSource(string modelDir = null, bool preferGpu = true)
        {
            modelDir ??= Path.Combine(AppContext.BaseDirectory, "models");
            string pp = Path.Combine(modelDir, PalmModelFile), lp = Path.Combine(modelDir, LandmarkModelFile);
            if (!File.Exists(pp) || !File.Exists(lp)) { NotReadyReason = "hand models not found in " + modelDir; Name = "MediaPipe hands (missing)"; return; }
            SessionOptions Opts(bool gpu)
            {
                var o = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
                if (gpu) { o.EnableMemoryPattern = false; o.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL; o.AppendExecutionProvider_DML(0); }
                else o.IntraOpNumThreads = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2));
                return o;
            }
            if (preferGpu)
            {
                try { _palm = new InferenceSession(pp, Opts(true)); _lm = new InferenceSession(lp, Opts(true)); UsingGpu = true; }
                catch { _palm?.Dispose(); _palm = null; }
            }
            if (_palm == null) { _palm = new InferenceSession(pp, Opts(false)); _lm = new InferenceSession(lp, Opts(false)); }
            _palmIn = _palm.InputMetadata.Keys.First();
            _lmIn = _lm.InputMetadata.Keys.First();
            _palmOut = _palm.OutputMetadata.Keys.ToArray();
            _lmOut = _lm.OutputMetadata.Keys.ToArray();
            _anchors = BuildAnchors();
            Name = "MediaPipe hands (" + (UsingGpu ? "DirectML" : "CPU") + ")";
        }

        public void Reset() => _tracked.Clear();

        public IReadOnlyList<HandLandmarks> Detect(CameraFrame frame, double timeSeconds)
        {
            var result = new List<HandLandmarks>();
            if (!IsReady || frame?.Bgra == null) return result;
            var sw = Stopwatch.StartNew();
            var img = new Img(frame);
            var rois = new List<Roi>(_tracked);
            LastUsedPalmDetector = false;
            if (rois.Count == 0) { rois = DetectPalms(img); LastUsedPalmDetector = true; }
            _tracked.Clear();
            foreach (var roi in rois)
            {
                var hand = RunLandmarks(img, roi, timeSeconds);
                if (hand == null) continue;
                // drop duplicates (two ROIs converging on the same hand)
                if (result.Any(h => (h[Joint.Wrist] - hand[Joint.Wrist]).Length2D < 0.5f * hand.Scale)) continue;
                result.Add(hand);
                _tracked.Add(RoiFromLandmarks(hand, img));
                if (result.Count >= MaxHands) break;
            }
            LastMs = sw.Elapsed.TotalMilliseconds;
            return result;
        }

        // ------------------------------------------------------------------ image access
        private readonly struct Img
        {
            public readonly byte[] Px; public readonly int Stride, X0, W, H;
            public Img(CameraFrame f)
            {
                Px = f.Bgra; Stride = f.Stride; H = f.Height;
                bool sbs = f.Width >= 2.4 * f.Height; // stereo side-by-side: analyse the left eye
                X0 = 0; W = sbs ? f.Width / 2 : f.Width;
            }
        }

        /// <summary>Fills an NHWC RGB [0,1] tensor; output pixel centre (u,v) maps to source (x,y) = O + u·Ux + v·Vx.</summary>
        private static void Sample(in Img img, float[] dst, int size, float ox, float oy, float uxx, float uxy, float vxx, float vxy)
        {
            int i = 0;
            for (int v = 0; v < size; v++)
            {
                float bx = ox + (v + 0.5f) * vxx, by = oy + (v + 0.5f) * vxy;
                for (int u = 0; u < size; u++, i += 3)
                {
                    float x = bx + (u + 0.5f) * uxx - 0.5f, y = by + (u + 0.5f) * uxy - 0.5f;
                    int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
                    float fx = x - xi, fy = y - yi;
                    float r = 0, g = 0, b = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        int sx = xi + (k & 1), sy = yi + (k >> 1);
                        if (sx < 0 || sy < 0 || sx >= img.W || sy >= img.H) continue;
                        float wgt = ((k & 1) == 1 ? fx : 1 - fx) * ((k >> 1) == 1 ? fy : 1 - fy);
                        int p = sy * img.Stride + (img.X0 + sx) * 4;
                        b += img.Px[p] * wgt; g += img.Px[p + 1] * wgt; r += img.Px[p + 2] * wgt;
                    }
                    dst[i] = r / 255f; dst[i + 1] = g / 255f; dst[i + 2] = b / 255f;
                }
            }
        }

        // ------------------------------------------------------------------ stage 1: palms
        private static float[] BuildAnchors()
        {
            // MediaPipe SSD anchors for the 192×192 palm model: stride 8 → 24×24×2, strides 16,16,16 → 12×12×6 = 2016
            var a = new List<float>(2016 * 2);
            foreach (var (grid, n) in new[] { (24, 2), (12, 6) })
                for (int y = 0; y < grid; y++)
                    for (int x = 0; x < grid; x++)
                        for (int k = 0; k < n; k++) { a.Add((x + 0.5f) / grid); a.Add((y + 0.5f) / grid); }
            return a.ToArray();
        }

        private List<Roi> DetectPalms(in Img img)
        {
            float scale = Math.Max(img.W, img.H), padX = (scale - img.W) / 2, padY = (scale - img.H) / 2;
            float s = scale / PalmSize;
            Sample(img, _palmBuf, PalmSize, -padX, -padY, s, 0, 0, s);
            using var input = OrtValue.CreateTensorValueFromMemory(_palmBuf, new long[] { 1, PalmSize, PalmSize, 3 });
            using var outs = _palm.Run(_run, new[] { _palmIn }, new[] { input }, _palmOut);
            float[] reg = null, sc = null;
            foreach (var o in outs)
            {
                var a = o.GetTensorDataAsSpan<float>().ToArray();
                if (a.Length == 2016 * 18) reg = a; else if (a.Length == 2016) sc = a;
            }
            if (reg == null || sc == null) return new List<Roi>();

            var cands = new List<(float score, float x1, float y1, float x2, float y2, int idx)>();
            for (int i = 0; i < 2016; i++)
            {
                float score = 1f / (1f + MathF.Exp(-Math.Clamp(sc[i], -80f, 80f)));
                if (score < PalmScoreThreshold) continue;
                float ax = _anchors[i * 2], ay = _anchors[i * 2 + 1];
                float cx = reg[i * 18] / PalmSize + ax, cy = reg[i * 18 + 1] / PalmSize + ay;
                float w = reg[i * 18 + 2] / PalmSize, h = reg[i * 18 + 3] / PalmSize;
                cands.Add((score, cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2, i));
            }
            cands.Sort((p, q) => q.score.CompareTo(p.score));
            var kept = new List<(float score, float x1, float y1, float x2, float y2, int idx)>();
            foreach (var c in cands)
            {
                if (kept.Any(k => IoU(k.x1, k.y1, k.x2, k.y2, c.x1, c.y1, c.x2, c.y2) > 0.3f)) continue;
                kept.Add(c);
                if (kept.Count >= MaxHands) break;
            }

            var rois = new List<Roi>();
            foreach (var k in kept)
            {
                int i = k.idx; float ax = _anchors[i * 2], ay = _anchors[i * 2 + 1];
                // 7 palm keypoints in source pixels: 0 wrist, 1 index MCP, 2 middle MCP, 3 ring MCP, 4 pinky MCP, 5/6 thumb
                var kx = new float[7]; var ky = new float[7];
                for (int j = 0; j < 7; j++)
                {
                    kx[j] = (reg[i * 18 + 4 + j * 2] / PalmSize + ax) * scale - padX;
                    ky[j] = (reg[i * 18 + 5 + j * 2] / PalmSize + ay) * scale - padY;
                }
                rois.Add(RoiFromPoints(kx, ky, 0, 2, shiftY: -0.4f, enlarge: 3.0f));
            }
            return rois;
        }

        private static float IoU(float ax1, float ay1, float ax2, float ay2, float bx1, float by1, float bx2, float by2)
        {
            float ix = Math.Max(0, Math.Min(ax2, bx2) - Math.Max(ax1, bx1)), iy = Math.Max(0, Math.Min(ay2, by2) - Math.Max(ay1, by1));
            float inter = ix * iy, u = (ax2 - ax1) * (ay2 - ay1) + (bx2 - bx1) * (by2 - by1) - inter;
            return u <= 0 ? 0 : inter / u;
        }

        /// <summary>
        /// Rotated square ROI: rotation makes the wrist→middle-finger direction point "up"; the box is the bounding box of the
        /// points in that rotated frame, shifted towards the fingers by shiftY·height and enlarged to a square of max(w,h)·enlarge.
        /// </summary>
        private static Roi RoiFromPoints(float[] xs, float[] ys, int from, int to, float shiftY, float enlarge)
        {
            float dx = xs[to] - xs[from], dy = ys[to] - ys[from];
            float ang = MathF.PI / 2 - MathF.Atan2(-dy, dx);
            ang -= 2 * MathF.PI * MathF.Floor((ang + MathF.PI) / (2 * MathF.PI));
            float c = MathF.Cos(ang), s = MathF.Sin(ang);
            float x0 = xs[from], y0 = ys[from];
            float minU = float.MaxValue, minV = float.MaxValue, maxU = float.MinValue, maxV = float.MinValue;
            for (int i = 0; i < xs.Length; i++)
            {
                float px = xs[i] - x0, py = ys[i] - y0;
                float u = c * px + s * py, v = -s * px + c * py; // Rᵀ·p
                minU = Math.Min(minU, u); maxU = Math.Max(maxU, u); minV = Math.Min(minV, v); maxV = Math.Max(maxV, v);
            }
            float w = maxU - minU, h = maxV - minV;
            float cu = (minU + maxU) / 2, cv = (minV + maxV) / 2 + shiftY * h;
            return new Roi { Cx = x0 + c * cu - s * cv, Cy = y0 + s * cu + c * cv, Side = Math.Max(w, h) * enlarge, Angle = ang };
        }

        // ------------------------------------------------------------------ stage 2: landmarks
        private HandLandmarks RunLandmarks(in Img img, Roi roi, double t)
        {
            if (roi.Side < 8) return null;
            float c = MathF.Cos(roi.Angle), s = MathF.Sin(roi.Angle), k = roi.Side / LmSize;
            // local (lx,ly) ∈ [-side/2, side/2] → source = centre + R·local, R = [[c,-s],[s,c]]
            float ox = roi.Cx + (-roi.Side / 2) * c - (-roi.Side / 2) * s;
            float oy = roi.Cy + (-roi.Side / 2) * s + (-roi.Side / 2) * c;
            Sample(img, _lmBuf, LmSize, ox, oy, c * k, s * k, -s * k, c * k);
            using var input = OrtValue.CreateTensorValueFromMemory(_lmBuf, new long[] { 1, LmSize, LmSize, 3 });
            using var outs = _lm.Run(_run, new[] { _lmIn }, new[] { input }, _lmOut);
            float[] lm = null; float presence = 1, handed = 0.5f;
            for (int oi = 0; oi < _lmOut.Length; oi++)
            {
                var a = outs[oi].GetTensorDataAsSpan<float>();
                if (_lmOut[oi] == "Identity") lm = a.ToArray();      // screen landmarks (224 px)
                else if (_lmOut[oi] == "Identity_1") presence = a[0]; // hand presence
                else if (_lmOut[oi] == "Identity_2") handed = a[0];   // handedness
            }
            if (lm == null || presence < PresenceThreshold) return null;
            var hand = new HandLandmarks { Confidence = presence, Time = t };
            // MediaPipe assumes a mirrored (selfie) image; our frames are not mirrored, so the label flips
            hand.Handedness = handed > 0.5f ? Handedness.Left : Handedness.Right;
            for (int j = 0; j < HandLandmarks.Count; j++)
            {
                float lx = (lm[j * 3] - LmSize / 2f) * k, ly = (lm[j * 3 + 1] - LmSize / 2f) * k, lz = lm[j * 3 + 2] * k;
                float x = roi.Cx + c * lx - s * ly, y = roi.Cy + s * lx + c * ly;
                hand.Points[j] = new Vec3(x / img.W, y / img.H, lz / img.W);
            }
            return hand;
        }

        private static readonly int[] RoiJoints = { 0, 1, 2, 3, 5, 6, 9, 10, 13, 14, 17, 18 };

        private static Roi RoiFromLandmarks(HandLandmarks h, in Img img)
        {
            var xs = new float[RoiJoints.Length]; var ys = new float[RoiJoints.Length];
            for (int i = 0; i < RoiJoints.Length; i++) { xs[i] = h.Points[RoiJoints[i]].X * img.W; ys[i] = h.Points[RoiJoints[i]].Y * img.H; }
            // wrist (index 0) → middle MCP (index 6 in RoiJoints = joint 9)
            return RoiFromPoints(xs, ys, 0, 6, shiftY: -0.1f, enlarge: 2.0f);
        }

        public void Dispose() { _palm?.Dispose(); _lm?.Dispose(); _run.Dispose(); }
    }
}
