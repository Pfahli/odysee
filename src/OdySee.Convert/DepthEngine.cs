using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;

namespace OdySee.Convert
{
    public enum DepthBackend { DirectML, Cpu }

    /// <summary>
    /// Runs a depth model on RGBA8 images of a fixed size and returns a depth map (0 = far, 1 = near; or raw model output).
    /// Two kinds:
    /// <list type="bullet">
    /// <item><b>Single</b>: one ONNX graph per frame (Depth Anything V2, Samsung MDE). Dynamic models get H×W pinned
    /// (DirectML is ~20× slower with free dimensions).</item>
    /// <item><b>VdaStream</b>: Video Depth Anything streaming export: encoder → bootstrap (first frame) / stream (31 cached
    /// frames) → depth + one new cache entry. The history follows upstream: first frame kept as an anchor, the first 2 plus the
    /// latest 29 entries are fed, packed [spatial, time, channels]. Reset on scene cuts.</item>
    /// </list>
    /// Inputs are ImageNet-normalised NCHW float. The backend surface is narrow so a TensorRT-for-RTX engine can slot in.
    /// </summary>
    public sealed class DepthEngine : IDisposable
    {
        static DepthEngine()
        {
            // HintPath references are not always in the app's deps.json: resolve ORT's managed deps from the app folder
            System.Runtime.Loader.AssemblyLoadContext.Default.Resolving += (ctx, name) =>
            {
                string p = Path.Combine(AppContext.BaseDirectory, name.Name + ".dll");
                return File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null;
            };
        }

        private readonly InferenceSession _session, _encoder, _bootstrap, _stream;
        private readonly RunOptions _run = new RunOptions();
        private readonly string _in, _out;
        private readonly float[] _input;
        private float _lo = float.NaN, _hi = float.NaN;

        public DepthModelInfo Model { get; }
        public int Width { get; }
        public int Height { get; }
        public DepthBackend Backend { get; }
        public double LastMs { get; private set; }
        /// <summary>True if the model outputs larger values for nearer points (disparity-like).</summary>
        public bool NearIsLarge { get; set; } = true;
        /// <summary>Return the model's raw output (no normalisation / clamping): for accuracy evaluation.</summary>
        public bool RawOutput { get; set; }
        /// <summary>Reset the temporal state (video models) when the picture changes completely. 0 = off.</summary>
        public float SceneCutThreshold { get; set; } = 0.18f;

        private SessionOptions Options(DepthBackend backend, out DepthBackend used)
        {
            var o = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
            foreach (var d in new[] { "batch_size", "batch", "N" }) o.AddFreeDimensionOverrideByName(d, 1);
            o.AddFreeDimensionOverrideByName("height", Height);
            o.AddFreeDimensionOverrideByName("width", Width);
            used = backend;
            if (backend == DepthBackend.DirectML)
            {
                o.EnableMemoryPattern = false; o.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
                try { o.AppendExecutionProvider_DML(0); } catch { used = DepthBackend.Cpu; }
            }
            return o;
        }

        public DepthEngine(DepthModelInfo model, int width, int height, DepthBackend backend = DepthBackend.DirectML)
        {
            Model = model;
            Width = model.FixedWidth > 0 ? model.FixedWidth : width;
            Height = model.FixedHeight > 0 ? model.FixedHeight : height;
            DepthBackend used;
            if (model.Kind == DepthModelKind.VdaStream)
            {
                _encoder = new InferenceSession(Path.Combine(model.Path, "encoder_fp16.onnx"), Options(backend, out used));
                _bootstrap = new InferenceSession(Path.Combine(model.Path, "bootstrap_fp16.onnx"), Options(backend, out used));
                _stream = new InferenceSession(Path.Combine(model.Path, "stream_fp16.onnx"), Options(backend, out used));
            }
            else
            {
                _session = new InferenceSession(DepthModelCatalog.LoadBytes(model), Options(backend, out used));
                _in = _session.InputMetadata.Keys.First();
                _out = _session.OutputMetadata.Keys.First();
            }
            Backend = used;
            _input = new float[3 * Width * Height];
        }

        private static readonly float[] Mean = { 0.485f, 0.456f, 0.406f }, Std = { 0.229f, 0.224f, 0.225f };

        /// <summary>rgba: Width×Height RGBA8 rows with the given pitch. depthOut: Width×Height values.</summary>
        public unsafe void Run(byte[] rgba, int pitch, float[] depthOut)
        {
            var sw = Stopwatch.StartNew();
            int plane = Width * Height;
            float s0 = 1f / (255f * Std[0]), s1 = 1f / (255f * Std[1]), s2 = 1f / (255f * Std[2]);
            float m0 = Mean[0] / Std[0], m1 = Mean[1] / Std[1], m2 = Mean[2] / Std[2];
            fixed (byte* src = rgba) fixed (float* dst = _input)
            {
                byte* s = src; float* d = dst; int w = Width;
                Parallel.For(0, Height, y =>
                {
                    byte* row = s + y * pitch; int o = y * w;
                    for (int x = 0; x < w; x++, row += 4, o++)
                    {
                        d[o] = row[0] * s0 - m0; d[plane + o] = row[1] * s1 - m1; d[2 * plane + o] = row[2] * s2 - m2;
                    }
                });
            }
            if (Model.Kind == DepthModelKind.VdaStream) { if (SceneCut(rgba, pitch)) ResetTemporal(); RunVda(depthOut); }
            else
            {
                using var input = OrtValue.CreateTensorValueFromMemory(_input, new long[] { 1, 3, Height, Width });
                using var outs = _session.Run(_run, new[] { _in }, new[] { input }, new[] { _out });
                Publish(outs[0].GetTensorDataAsSpan<float>(), depthOut);
            }
            LastMs = sw.Elapsed.TotalMilliseconds;
        }

        private void Publish(ReadOnlySpan<float> r, float[] depthOut)
        {
            int n = Math.Min(r.Length, depthOut.Length);
            if (RawOutput) { r.Slice(0, n).CopyTo(depthOut); return; }
            // robust range from a subsample, smoothed over time (stops "breathing" of the depth)
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < n; i += 7) { float v = r[i]; if (v < lo) lo = v; if (v > hi) hi = v; }
            if (float.IsNaN(_lo)) { _lo = lo; _hi = hi; } else { _lo += (lo - _lo) * 0.15f; _hi += (hi - _hi) * 0.15f; }
            float inv = 1f / Math.Max(1e-6f, _hi - _lo), l0 = _lo;
            bool near = NearIsLarge;
            for (int i = 0; i < n; i++)
            {
                float v = (r[i] - l0) * inv; v = v < 0 ? 0 : v > 1 ? 1 : v;
                depthOut[i] = near ? v : 1 - v;
            }
        }

        // ================================================================ Video Depth Anything (streaming)
        private const int VdaContext = 32;
        private readonly List<float[][]> _history = new List<float[][]>();
        private int _frameId = -1;
        private int[] _cacheSpatial, _cacheChannels;
        private float[] _lumaSig;

        public void ResetTemporal() { _history.Clear(); _frameId = -1; _lo = _hi = float.NaN; }

        private unsafe bool SceneCut(byte[] rgba, int pitch)
        {
            if (SceneCutThreshold <= 0) return false;
            var sig = new float[16];
            for (int by = 0; by < 4; by++)
                for (int bx = 0; bx < 4; bx++)
                {
                    float sum = 0; int cnt = 0;
                    for (int y = by * Height / 4; y < (by + 1) * Height / 4; y += 4)
                        for (int x = bx * Width / 4; x < (bx + 1) * Width / 4; x += 4)
                        { int o = y * pitch + x * 4; sum += rgba[o] * 0.299f + rgba[o + 1] * 0.587f + rgba[o + 2] * 0.114f; cnt++; }
                    sig[by * 4 + bx] = sum / Math.Max(1, cnt) / 255f;
                }
            bool cut = false;
            if (_lumaSig != null) { float d = 0; for (int i = 0; i < 16; i++) d += Math.Abs(sig[i] - _lumaSig[i]); cut = d / 16 > SceneCutThreshold; }
            _lumaSig = sig;
            return cut;
        }

        private void RunVda(float[] depthOut)
        {
            using var px = OrtValue.CreateTensorValueFromMemory(_input, new long[] { 1, 3, Height, Width });
            using var feats = _encoder.Run(_run, new[] { "pixels" }, new[] { px }, new[] { "feat1", "feat2", "feat3", "feat4" });
            bool first = _frameId < 0;
            var names = new List<string> { "feat1", "feat2", "feat3", "feat4" };
            var values = new List<OrtValue> { feats[0], feats[1], feats[2], feats[3] };
            var owned = new List<OrtValue>();
            if (!first)
            {
                // upstream selection: first 2 (anchor) + latest 29
                var sel = _history.Take(2).Concat(_history.Skip(Math.Max(2, _history.Count - (VdaContext - 3)))).ToList();
                for (int c = 0; c < 8; c++)
                {
                    int sp = _cacheSpatial[c], ch = _cacheChannels[c], t = sel.Count;
                    var packed = new float[sp * t * ch];
                    for (int p = 0; p < sp; p++)
                        for (int k = 0; k < t; k++)
                            Array.Copy(sel[k][c], p * ch, packed, (p * t + k) * ch, ch);
                    var v = OrtValue.CreateTensorValueFromMemory(packed, new long[] { sp, t, ch });
                    owned.Add(v); names.Add("cache" + c); values.Add(v);
                }
            }
            var outNames = new[] { "depth" }.Concat(Enumerable.Range(0, 8).Select(c => (first ? "cache" : "nextCache") + c)).ToArray();
            using (var outs = (first ? _bootstrap : _stream).Run(_run, names, values, outNames))
            {
                Publish(outs[0].GetTensorDataAsSpan<float>(), depthOut);
                var entry = new float[8][];
                if (first) { _cacheSpatial = new int[8]; _cacheChannels = new int[8]; }
                for (int c = 0; c < 8; c++)
                {
                    var shape = outs[1 + c].GetTensorTypeAndShape().Shape; // [spatial, 1, channels]
                    if (first) { _cacheSpatial[c] = (int)shape[0]; _cacheChannels[c] = (int)shape[2]; }
                    entry[c] = outs[1 + c].GetTensorDataAsSpan<float>().ToArray();
                }
                _frameId++;
                if (_frameId == 0) { for (int i = 0; i < VdaContext; i++) _history.Add(entry); }
                else _history.Add(entry);
                if (_frameId + VdaContext > 42) _history.RemoveAt(1);
            }
            foreach (var v in owned) v.Dispose();
        }

        public void Dispose() { _session?.Dispose(); _encoder?.Dispose(); _bootstrap?.Dispose(); _stream?.Dispose(); _run.Dispose(); }
    }
}
