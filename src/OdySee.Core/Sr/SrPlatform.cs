using System;
using System.IO;
using System.Runtime.InteropServices;
using OdySee.Native;

namespace OdySee.Sr
{
    /// <summary>
    /// Thin wrapper over the LeiaSR Platform C-ABI shim the official Hub uses (docs/re/01-device-protocol.md §7):
    /// SR context + switchable lens hint. With it, any app can request 3D on/off <i>through</i> the SR runtime,
    /// which is the cooperative way that keeps SRService and the weaver in sync.
    /// <para>Loads <c>SimulatedRealityCore.dll</c> / <c>SimulatedRealityDisplays.dll</c> from the LeiaSR install at runtime, so
    /// this assembly works (and reports <see cref="IsAvailable"/> = false) on machines without the platform.</para>
    /// </summary>
    public sealed class SrPlatform : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FnNew();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FnPtr(IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FnPtrRet(IntPtr p);

        private static IntPtr _core, _displays;
        private static string _loadError;

        private readonly FnPtr _initialize, _deleteContext, _lensEnable, _lensDisable;
        private readonly FnPtrRet _deleteLensHint;
        private IntPtr _ctx, _lensHint;

        public static string InstallDir
        {
            get
            {
                // The SDK documents HKLM\SOFTWARE\Dimenco\Simulated Reality (default value) as the install root.
                try
                {
                    using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Dimenco\Simulated Reality"))
                    {
                        var v = k?.GetValue(null) as string;
                        if (!string.IsNullOrEmpty(v) && Directory.Exists(Path.Combine(v, "bin"))) return Path.Combine(v, "bin");
                    }
                }
                catch { }
                return @"C:\Program Files\LeiaSR\Platform\bin";
            }
        }

        public static bool IsAvailable => TryLoad();
        public static string LoadError { get { TryLoad(); return _loadError; } }

        private static bool TryLoad()
        {
            if (_core != IntPtr.Zero && _displays != IntPtr.Zero) return true;
            string dir = InstallDir;
            if (!File.Exists(Path.Combine(dir, "SimulatedRealityCore.dll"))) { _loadError = "LeiaSR Platform not found in " + dir; return false; }
            Win32.SetDllDirectoryW(dir);
            _core = Win32.LoadLibraryW(Path.Combine(dir, "SimulatedRealityCore.dll"));
            _displays = Win32.LoadLibraryW(Path.Combine(dir, "SimulatedRealityDisplays.dll"));
            if (_core == IntPtr.Zero || _displays == IntPtr.Zero) { _loadError = "LoadLibrary failed: " + Marshal.GetLastWin32Error(); return false; }
            return true;
        }

        private static T Fn<T>(IntPtr lib, string name) where T : Delegate
        {
            IntPtr p = Win32.GetProcAddress(lib, name);
            if (p == IntPtr.Zero) throw new EntryPointNotFoundException(name);
            return Marshal.GetDelegateForFunctionPointer<T>(p);
        }

        /// <summary>Creates and initialises an SR context (throws if the platform/SRService is not available).</summary>
        public SrPlatform()
        {
            if (!TryLoad()) throw new DllNotFoundException(_loadError);
            var newCtx = Fn<FnNew>(_core, "newSRContext");
            _initialize = Fn<FnPtr>(_core, "initializeSRContext");
            _deleteContext = Fn<FnPtr>(_core, "deleteSRContext");
            var createHint = Fn<FnPtrRet>(_displays, "createSwitchableLensHint");
            _deleteLensHint = Fn<FnPtrRet>(_displays, "deleteSwitchableLensHint");
            _lensEnable = Fn<FnPtr>(_displays, "lensEnableHint");
            _lensDisable = Fn<FnPtr>(_displays, "lensDisableHint");

            _ctx = newCtx();
            if (_ctx == IntPtr.Zero) throw new InvalidOperationException("newSRContext returned null (is SRService running?)");
            _lensHint = createHint(_ctx);
            _initialize(_ctx); // the official Hub creates its senses before initialising the context
        }

        /// <summary>Ask the platform to switch the lenticular lens on (3D).</summary>
        public void EnableLens() { if (_lensHint != IntPtr.Zero) _lensEnable(_lensHint); }

        /// <summary>Ask the platform to switch the lens off (2D).</summary>
        public void DisableLens() { if (_lensHint != IntPtr.Zero) _lensDisable(_lensHint); }

        public void Dispose()
        {
            if (_lensHint != IntPtr.Zero) { try { _deleteLensHint(_lensHint); } catch { } _lensHint = IntPtr.Zero; }
            if (_ctx != IntPtr.Zero) { try { _deleteContext(_ctx); } catch { } _ctx = IntPtr.Zero; }
        }
    }
}
