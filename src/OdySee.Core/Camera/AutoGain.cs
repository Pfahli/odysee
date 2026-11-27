using System;

namespace OdySee.Camera
{
    /// <summary>
    /// Software auto-brightness for camera frames (BGRA, in place). The Odyssey's IR tracking camera runs with the short
    /// exposure the eye tracker wants (pupil glints), so hands and faces are very dim; this stretches the levels between the
    /// 1st and 99.5th luminance percentile to the full range (gain capped), with a slight gamma lift for the shadows.
    /// The levels are smoothed over frames so the picture does not pump. Works for any source, including the shared
    /// eye-tracker frames whose camera settings OdySee cannot change.
    /// </summary>
    public sealed class AutoGain
    {
        public bool Enabled { get; set; } = true;
        public float MaxGain { get; set; } = 16f;
        public float Gamma { get; set; } = 0.75f;      // < 1 lifts shadows
        public float Smoothing { get; set; } = 0.15f;  // per frame, 0..1
        public float Gain { get; private set; } = 1f;

        private float _lo = -1, _hi = -1;
        private readonly byte[] _lut = new byte[256];
        private readonly int[] _hist = new int[256];

        public void Apply(CameraFrame f)
        {
            if (!Enabled || f?.Bgra == null || f.Width <= 0 || f.Height <= 0) return;
            var b = f.Bgra; int stride = f.Stride > 0 ? f.Stride : f.Width * 4;
            Array.Clear(_hist, 0, 256);
            int n = 0;
            for (int y = 0; y < f.Height; y += 4)
            {
                int row = y * stride;
                for (int x = 0; x < f.Width; x += 4)
                {
                    int i = row + x * 4;
                    if (i + 2 >= b.Length) break;
                    _hist[(b[i] * 29 + b[i + 1] * 150 + b[i + 2] * 77) >> 8]++; n++;
                }
            }
            if (n == 0) return;
            int lo = Percentile(n * 0.01), hi = Percentile(n * 0.995);
            if (hi - lo < 4) hi = lo + 4;
            if (_lo < 0) { _lo = lo; _hi = hi; }
            else { _lo += (lo - _lo) * Smoothing; _hi += (hi - _hi) * Smoothing; }
            float range = Math.Max(255f / MaxGain, _hi - _lo);
            Gain = 255f / range;
            for (int v = 0; v < 256; v++)
            {
                float t = Math.Max(0, Math.Min(1, (v - _lo) / range));
                _lut[v] = (byte)(Math.Pow(t, Gamma) * 255 + 0.5);
            }
            int len = Math.Min(b.Length, f.Height * stride);
            for (int i = 0; i + 3 < len; i += 4) { b[i] = _lut[b[i]]; b[i + 1] = _lut[b[i + 1]]; b[i + 2] = _lut[b[i + 2]]; }
        }

        private int Percentile(double count)
        {
            long acc = 0;
            for (int v = 0; v < 256; v++) { acc += _hist[v]; if (acc >= count) return v; }
            return 255;
        }
    }
}
