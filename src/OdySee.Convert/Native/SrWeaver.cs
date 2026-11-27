using System.Runtime.InteropServices;

namespace OdySee.Convert.Native
{
    /// <summary>
    /// Glasses-free 3D on SR displays (Samsung Odyssey 3D …) with the LeiaSR DX11 weaver, through OdySeeSrWeave.dll
    /// (src/OdySee.SrWeave, a thin C shim over SR::CreateDX11Weaver; it needs no Leia SDK and resolves the installed runtime). The weaver reads
    /// a side-by-side texture and weaves it into the currently bound render target; the app presents. Works in a window
    /// (runtime ≥ 1.34) and full screen.
    /// </summary>
    public sealed unsafe class SrWeaver : IDisposable
    {
        public const string ShimName = "OdySeeSrWeave.dll";
        public const string DefaultRuntimeDir = @"C:\Program Files\LeiaSR\Platform\bin";

        private static IntPtr _lib;
        private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, double, IntPtr*, int> _create;
        private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, int, void> _setInput;
        private static delegate* unmanaged[Cdecl]<IntPtr, void> _weave;
        private static delegate* unmanaged[Cdecl]<IntPtr, float*, float*, void> _eyes;
        private static delegate* unmanaged[Cdecl]<IntPtr, void> _destroy;
        private static string _loadError;

        private IntPtr _h;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr AddDllDirectory(string dir);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibraryW(string path);

        /// <summary>Path of the shim next to the application, or null.</summary>
        public static string ShimPath { get { var p = Path.Combine(AppContext.BaseDirectory, ShimName); return File.Exists(p) ? p : null; } }

        /// <summary>True if the shim and the LeiaSR runtime are installed (it does not check that an SR display is attached).</summary>
        public static bool IsInstalled => ShimPath != null && File.Exists(Path.Combine(DefaultRuntimeDir, "SimulatedRealityDirectX.dll"));

        public static string LoadError => _loadError;

        private static bool Load()
        {
            if (_lib != IntPtr.Zero) return true;
            if (_loadError != null) return false;
            try
            {
                var shim = ShimPath ?? throw new FileNotFoundException(ShimName + " not found next to the application (build src/OdySee.SrWeave)");
                // LeiaSR ships an old VC++ runtime (14.16): make sure the system one is in the process first (see App.PreloadSystemVcRuntime)
                foreach (var dll in new[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "concrt140.dll" })
                { var f = Path.Combine(Environment.SystemDirectory, dll); if (File.Exists(f)) LoadLibraryW(f); }
                AddDllDirectory(DefaultRuntimeDir);
                const uint SEARCH_DEFAULT_DIRS = 0x1000, SEARCH_DLL_LOAD_DIR = 0x100;
                _lib = LoadLibraryExW(shim, IntPtr.Zero, SEARCH_DEFAULT_DIRS | SEARCH_DLL_LOAD_DIR);
                if (_lib == IntPtr.Zero) throw new DllNotFoundException($"{ShimName} could not be loaded (error {Marshal.GetLastWin32Error()}; LeiaSR runtime missing?)");
                _create = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, double, IntPtr*, int>)NativeLibrary.GetExport(_lib, "osw_create");
                _setInput = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, int, void>)NativeLibrary.GetExport(_lib, "osw_set_input");
                _weave = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(_lib, "osw_weave");
                _eyes = (delegate* unmanaged[Cdecl]<IntPtr, float*, float*, void>)NativeLibrary.GetExport(_lib, "osw_eyes");
                _destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(_lib, "osw_destroy");
                return true;
            }
            catch (Exception ex) { _loadError = ex.Message; _lib = IntPtr.Zero; return false; }
        }

        /// <summary>Creates a weaver for the window (call on the thread that owns the D3D11 immediate context).</summary>
        public static SrWeaver Create(IntPtr d3dContext, IntPtr hwnd, double timeoutSeconds, out string error)
        {
            error = null;
            if (!Load()) { error = _loadError; return null; }
            IntPtr h;
            int rc = _create(d3dContext, hwnd, timeoutSeconds, &h);
            if (rc != 0 || h == IntPtr.Zero)
            {
                error = rc switch { 1 => "SR service not reachable", 2 => "the SR runtime could not create a weaver (no SR display?)", 3 => "SR runtime error", 5 => "LeiaSR runtime not found (installed with the Samsung Odyssey 3D Hub)", _ => "weaver error " + rc };
                return null;
            }
            return new SrWeaver { _h = h };
        }

        /// <summary>The side-by-side input: left | right, each view <paramref name="viewWidth"/> × <paramref name="height"/>.</summary>
        public void SetInput(IntPtr srv, int viewWidth, int height, int dxgiFormat) { if (_h != IntPtr.Zero) _setInput(_h, srv, viewWidth, height, dxgiFormat); }

        /// <summary>Weaves into the currently bound render target.</summary>
        public void Weave() { if (_h != IntPtr.Zero) _weave(_h); }

        public (float lx, float ly, float lz, float rx, float ry, float rz) Eyes()
        {
            if (_h == IntPtr.Zero) return default;
            float* l = stackalloc float[3]; float* r = stackalloc float[3];
            _eyes(_h, l, r);
            return (l[0], l[1], l[2], r[0], r[1], r[2]);
        }

        public void Dispose() { var h = _h; _h = IntPtr.Zero; if (h != IntPtr.Zero) _destroy(h); }
    }
}
