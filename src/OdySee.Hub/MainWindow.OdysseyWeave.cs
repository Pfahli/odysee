using System.Diagnostics;
using System.IO;

namespace OdySee.HubApp
{
    /// <summary>
    /// Glasses-free 3D for the 3D player on the Odyssey 3D, until OdySee has its own LeiaSR weaver: the player renders SBS
    /// full screen and Samsung's weaver (Conversion\Odyssey3DPlayer.exe "&lt;hwnd&gt; true &lt;cuda cores&gt;", docs/re/02) captures and
    /// weaves that window. It only accepts a full-screen window at the native 3840×2160 ("Full screen size not native UHD").
    /// To shorten the switch, the panel's 3D flag is set at once over USB and the weaver starts the moment the window exists.
    /// </summary>
    public partial class MainWindow
    {
        private Process _samsungWeaver;
        private bool _weaveSet3D;

        private static string SamsungWeaverExe
        {
            get
            {
                var dir = OdySee.Proxy.HubInstallation.HubDir;
                var p = dir == null ? null : Path.Combine(dir, "Conversion", "Odyssey3DPlayer.exe");
                return p != null && File.Exists(p) ? p : null;
            }
        }

        /// <summary>True if the monitor (\\.\DISPLAYn) is a Samsung Odyssey 3D (EDID SAM7860 "Odyssey G90XF").</summary>
        internal static bool IsOdyssey3D(string adapterDevice)
        {
            try
            {
                return OdySee.Displays.MonitorIdentity.Enumerate().Any(m =>
                    string.Equals(m.AdapterDevice, adapterDevice, StringComparison.OrdinalIgnoreCase) && m.ManufacturerId == "SAM" &&
                    (string.Equals(m.ProductCode, "7860", StringComparison.OrdinalIgnoreCase) || (m.FriendlyName ?? "").Contains("G90XF") || (m.FriendlyName ?? "").Contains("Odyssey 3D")));
            }
            catch { return false; }
        }

        /// <summary>
        /// Before anything starts 3D: is the Odyssey's USB upstream cable connected? Without it there is no eye tracking, nothing is
        /// woven and the lens stays 2D. Asks to connect it (check again / start anyway / cancel). True = go ahead.
        /// </summary>
        private bool CheckOdysseyUsb(string what)
        {
            if (!OdysseyConnected()) return true;          // no Odyssey: nothing to check
            while (OdySee.Displays.OdysseyUsb.Connected() == false)
            {
                Log(what + ": the Odyssey 3D's USB cable is not connected");
                var r = System.Windows.MessageBox.Show(this,
                    "The Odyssey 3D's USB cable is not connected.\n\nWithout it there is no eye tracking: the picture is not woven and the screen does not switch to 3D " +
                    "(you only see side by side).\n\nConnect the USB upstream cable (monitor → PC), then:\n\nYes = check again    No = start anyway    Cancel = don't start",
                    "OdySee: " + what, System.Windows.MessageBoxButton.YesNoCancel, System.Windows.MessageBoxImage.Warning);
                if (r == System.Windows.MessageBoxResult.No) return true;
                if (r != System.Windows.MessageBoxResult.Yes) return false;
            }
            return true;
        }

        /// <summary>True if any connected monitor is a Samsung Odyssey 3D.</summary>
        internal static bool OdysseyConnected()
        {
            try { return OdySee.Displays.MonitorIdentity.Enumerate().Any(m => IsOdyssey3D(m.AdapterDevice)); } catch { return false; }
        }

#if HAS_ONNX
        /// <summary>
        /// OdySee's own LeiaSR weaver (OdySeeSrWeave.dll): glasses-free 3D in a window or full screen, no Samsung player needed.
        /// Used whenever an Odyssey 3D is connected and the shim is installed. Returns true when it will weave.
        /// </summary>
        private bool PrepareOwnWeave(OdySee.Convert.ConverterOptions opt, string who = "3D player")
        {
            if (!OdySee.Convert.Native.SrWeaver.IsInstalled || !OdysseyConnected()) return false;
            opt.SrWeave = true;
            _weaveSet3D = true;
            _ = Set3D(true, who + " (LeiaSR weaver)");
            return true;
        }

        /// <summary>Arms the hand-off if the player goes full screen on an Odyssey 3D. Returns true when it will weave.</summary>
        private bool PrepareOdysseyWeave(OdySee.Convert.StereoConverter conv, string outputMonitor)
        {
            var exe = SamsungWeaverExe;
            if (outputMonitor == null || exe == null || !IsOdyssey3D(outputMonitor)) return false;
            _weaveSet3D = true;
            _ = Set3D(true, "3D player");                       // the lens switch takes ~1–2 s: start it now, in parallel with decoding
            conv.WindowCreated += hwnd => Task.Run(() => StartSamsungWeaver(exe, hwnd, conv.Stats.Adapter));
            return true;
        }
#endif

        private void StartSamsungWeaver(string exe, IntPtr hwnd, string adapter)
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("Odyssey3DPlayer")) { try { p.Kill(); p.WaitForExit(2000); } catch { } }
                int cores = CudaCores(adapter);
                _samsungWeaver = Process.Start(new ProcessStartInfo(exe, $"{hwnd.ToInt64()} true {cores}") { WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = false });
                Dispatcher.BeginInvoke(new Action(() => Log($"player: Samsung weaver started for window {hwnd.ToInt64()} ({cores} CUDA cores)")));
            }
            catch (Exception ex) { Dispatcher.BeginInvoke(new Action(() => Log("player: Samsung weaver failed: " + ex.Message))); }
        }

        private void StopOdysseyWeave()
        {
            var w = _samsungWeaver; _samsungWeaver = null;
            if (w != null) { try { if (!w.HasExited) w.Kill(); } catch { } }
            if (_weaveSet3D) { _weaveSet3D = false; _ = Set3D(false, "3D player stopped"); }
        }

        /// <summary>CUDA core count Samsung's weaver expects (its hub computes it with ManagedCuda); from the GPU name, else a safe default.</summary>
        internal static int CudaCores(string adapter)
        {
            var a = (adapter ?? "").ToUpperInvariant();
            (string name, int cores)[] table =
            {
                ("5090", 21760), ("5080", 10752), ("5070 TI", 8960), ("5070", 6144), ("5060 TI", 4608), ("5060", 3840),
                ("4090", 16384), ("4080 SUPER", 10240), ("4080", 9728), ("4070 TI SUPER", 8448), ("4070 TI", 7680), ("4070 SUPER", 7168), ("4070", 5888), ("4060 TI", 4352), ("4060", 3072),
                ("3090 TI", 10752), ("3090", 10496), ("3080 TI", 10240), ("3080", 8704), ("3070 TI", 6144), ("3070", 5888), ("3060 TI", 4864), ("3060", 3584),
                ("2080 TI", 4352), ("2080 SUPER", 3072), ("2080", 2944), ("2070 SUPER", 2560), ("2070", 2304), ("2060 SUPER", 2176), ("2060", 1920),
            };
            foreach (var (name, cores) in table) if (a.Contains(name)) return cores;
            return 4352;
        }
    }
}
