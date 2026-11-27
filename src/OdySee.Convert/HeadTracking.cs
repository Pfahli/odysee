using System.Runtime.InteropServices;

namespace OdySee.Convert
{
    /// <summary>A head position in millimetres, display coordinates (x right, y up, z towards the viewer; origin = screen centre).</summary>
    public readonly struct HeadPosition
    {
        public readonly double X, Y, Z; public readonly bool Valid;
        public HeadPosition(double x, double y, double z) { X = x; Y = y; Z = z; Valid = true; }
        public override string ToString() => Valid ? $"({X:0},{Y:0},{Z:0}) mm" : "none";
    }

    public interface IHeadSource : IDisposable
    {
        string Name { get; }
        bool IsAvailable { get; }
        string Status { get; }
        /// <summary>Latest head position (thread-safe).</summary>
        HeadPosition Current { get; }
    }

    /// <summary>
    /// The LeiaSR eye tracker (the Odyssey's own stereo camera tracking) through the SR C API:
    /// newSRContext → createEyeTracker → createEyePairListener(callback) → initializeSRContext. SR_eyePair = {u64 frameId,
    /// u64 time µs, double left[3], double right[3]} in mm; the head is the midpoint of both eyes. Loaded at runtime from
    /// the LeiaSR install, so it works alongside the Samsung Hub and 3D (it is the same data the weaver uses).
    /// </summary>
    public sealed unsafe class SrEyeTrackerHead : IHeadSource
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FnNew();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FnPtr(IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FnPtrRet(IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FnListener(IntPtr tracker, IntPtr callback);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibraryW(string p);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr m, string n);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool SetDllDirectoryW(string p);

        private static SrEyeTrackerHead _instance; // the C callback has no user pointer
        private IntPtr _ctx, _tracker, _listener;
        private FnPtr _deleteCtx, _deleteListener;
        private HeadPosition _cur;
        private long _updates;

        public string Name => "LeiaSR eye tracker";
        public bool IsAvailable { get; }
        public string Status { get; private set; }
        public HeadPosition Current => _cur;
        public long Updates => Interlocked.Read(ref _updates);

        public SrEyeTrackerHead()
        {
            try
            {
                string dir = OdySee.Sr.SrPlatform.InstallDir;
                string core = Path.Combine(dir, "SimulatedRealityCore.dll"), face = Path.Combine(dir, "SimulatedRealityFaceTrackers.dll");
                if (!File.Exists(core) || !File.Exists(face)) { Status = "LeiaSR runtime not installed"; return; }
                SetDllDirectoryW(dir);
                IntPtr hc = LoadLibraryW(core), hf = LoadLibraryW(face);
                if (hc == IntPtr.Zero || hf == IntPtr.Zero) { Status = "could not load the LeiaSR runtime"; return; }
                T F<T>(IntPtr lib, string n) where T : Delegate { var p = GetProcAddress(lib, n); if (p == IntPtr.Zero) throw new EntryPointNotFoundException(n); return Marshal.GetDelegateForFunctionPointer<T>(p); }
                var newCtx = F<FnNew>(hc, "newSRContext");
                var init = F<FnPtr>(hc, "initializeSRContext");
                _deleteCtx = F<FnPtr>(hc, "deleteSRContext");
                var createTracker = F<FnPtrRet>(hf, "createEyeTracker");
                var createListener = F<FnListener>(hf, "createEyePairListener");
                _deleteListener = F<FnPtr>(hf, "deleteEyePairListener");
                _ctx = newCtx();
                if (_ctx == IntPtr.Zero) { Status = "SR service not running"; return; }
                _tracker = createTracker(_ctx);
                _instance = this;
                _listener = createListener(_tracker, (IntPtr)(delegate* unmanaged[Cdecl]<EyePair*, void>)&OnEyePair);
                init(_ctx);
                IsAvailable = true; Status = "waiting for eye data";
            }
            catch (Exception ex) { Status = ex.Message; }
        }

        [StructLayout(LayoutKind.Sequential)] private struct EyePair { public ulong FrameId, Time; public double Lx, Ly, Lz, Rx, Ry, Rz; }

        // x64: a 64-byte struct passed by value arrives as a pointer to a copy
        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
        private static void OnEyePair(EyePair* e)
        {
            var me = _instance; if (me == null || e == null) return;
            if (e->Lz <= 0 && e->Rz <= 0) return; // no user
            me._cur = new HeadPosition((e->Lx + e->Rx) / 2, (e->Ly + e->Ry) / 2, (e->Lz + e->Rz) / 2);
            Interlocked.Increment(ref me._updates);
            me.Status = "tracking";
        }

        public void Dispose()
        {
            if (_instance == this) _instance = null;
            try { if (_listener != IntPtr.Zero) _deleteListener(_listener); } catch { }
            try { if (_ctx != IntPtr.Zero) _deleteCtx(_ctx); } catch { }
            _listener = _ctx = IntPtr.Zero;
        }
    }

    /// <summary>Simulated head for testing without the Odyssey: the mouse position over the screen = head position.</summary>
    public sealed class MouseHead : IHeadSource
    {
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        public string Name => "Simulated (mouse = head)";
        public bool IsAvailable => true;
        public string Status => "mouse position over the primary screen";
        /// <summary>Head travel the full screen width/height maps to (mm).</summary>
        public double RangeMm { get; set; } = 300;
        public HeadPosition Current
        {
            get
            {
                if (!GetCursorPos(out var p)) return default;
                double w = Math.Max(1, GetSystemMetrics(0)), h = Math.Max(1, GetSystemMetrics(1));
                return new HeadPosition((p.X / w - 0.5) * RangeMm, (0.5 - p.Y / h) * RangeMm * h / w, 650);
            }
        }
        public void Dispose() { }
    }

    /// <summary>
    /// Turns a head position into the look-around offset the stereo shader uses: relative to the calibrated rest position,
    /// normalised by <see cref="RangeMm"/>, smoothed (exponential, frame-rate independent) and extrapolated a little to hide
    /// tracker latency.
    /// </summary>
    public sealed class HeadFilter
    {
        public double RangeMm { get; set; } = 250;
        public double SmoothingMs { get; set; } = 40;
        public double PredictMs { get; set; } = 20;
        public double RestX { get; set; }
        public double RestY { get; set; }
        private double _x, _y, _vx, _vy; private bool _init; private double _lastT;

        public void Recenter(HeadPosition p) { if (p.Valid) { RestX = p.X; RestY = p.Y; } }

        /// <summary>Returns the offset in −1…1 (x right, y up).</summary>
        public (float x, float y) Update(HeadPosition p, double tSeconds)
        {
            if (!p.Valid) { _x *= 0.95; _y *= 0.95; return ((float)_x, (float)_y); } // drift back to centre when the user leaves
            double nx = Math.Clamp((p.X - RestX) / RangeMm, -1, 1), ny = Math.Clamp((p.Y - RestY) / RangeMm, -1, 1);
            if (!_init) { _x = nx; _y = ny; _init = true; _lastT = tSeconds; return ((float)_x, (float)_y); }
            double dt = Math.Max(1e-4, tSeconds - _lastT); _lastT = tSeconds;
            double a = 1 - Math.Exp(-dt * 1000 / Math.Max(1, SmoothingMs));
            double px = _x, py = _y;
            _x += (nx - _x) * a; _y += (ny - _y) * a;
            _vx += ((_x - px) / dt - _vx) * a; _vy += ((_y - py) / dt - _vy) * a;
            double k = PredictMs / 1000;
            return ((float)Math.Clamp(_x + _vx * k, -1, 1), (float)Math.Clamp(_y + _vy * k, -1, 1));
        }
    }
}

namespace OdySee.Convert
{
    /// <summary>Uses a 6DoF pose source (OpenTrack webcam / glasses bridge) as the head-position input for look-around.</summary>
    public sealed class PoseHeadSource : IHeadSource
    {
        private readonly OdySee.Glasses.IHeadPoseSource _src;
        public PoseHeadSource(OdySee.Glasses.IHeadPoseSource src) { _src = src; }
        public string Name => _src.Name + " (position)";
        public bool IsAvailable => _src.IsAvailable && _src.Dof >= 6;
        public string Status => _src.Dof >= 6 ? _src.Status : "this source has no position (3DoF)";
        public HeadPosition Current
        {
            get { var p = _src.Current; return p.HasPosition ? new HeadPosition(p.PositionMm.X, p.PositionMm.Y, 650 + p.PositionMm.Z) : default; }
        }
        public void Dispose() { }
    }
}
