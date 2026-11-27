using System.Runtime.InteropServices;
using System.Windows;

namespace OdySee.HubApp
{
    /// <summary>
    /// Hand control for the 3D player and the 3D library: while either runs, the hand pointer (camera hand model on the eye tracker's
    /// shared camera) drives the real cursor, mapped onto the Odyssey's screen only; pinch = click, hold the pinch = drag (seek bar).
    /// Afterwards the previous hand / camera state comes back.
    /// </summary>
    public partial class MainWindow
    {
        private bool _handMediaOn, _handMediaCam, _handPrevCursor;
        private int _handPrevSource;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEX { public int cbSize; public RECTI rcMonitor, rcWork; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice; }
        [StructLayout(LayoutKind.Sequential)] private struct RECTI { public int Left, Top, Right, Bottom; }
        private delegate bool MonitorEnumProc(IntPtr m, IntPtr dc, ref RECTI r, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr m, ref MONITORINFOEX mi);

        /// <summary>Screen rectangle of a monitor (\\.\DISPLAYn) in physical pixels, or null.</summary>
        private static (int l, int t, int w, int h)? MonitorRectOf(string device)
        {
            (int, int, int, int)? found = null;
            if (device == null) return null;
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr dc, ref RECTI r, IntPtr d) =>
            {
                var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfoW(m, ref mi) && string.Equals(mi.szDevice, device, StringComparison.OrdinalIgnoreCase))
                    found = (mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right - mi.rcMonitor.Left, mi.rcMonitor.Bottom - mi.rcMonitor.Top);
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private async void HandMediaStart(string monitor, string who)
        {
            if (!_cfg.HandControlMedia || _handMediaOn || _handEngine == null) return;
            _handMediaOn = true;
            _handPrevSource = CmbHandSource.SelectedIndex; _handPrevCursor = ChkHandCursor.IsChecked == true;
            // the hand covers the Odyssey only (it is the screen the player / library fills)
            var r = MonitorRectOf(monitor);
            if (r != null) { _handEngine.ScreenLeft = r.Value.l; _handEngine.ScreenTop = r.Value.t; _handEngine.ScreenWidth = r.Value.w; _handEngine.ScreenHeight = r.Value.h; }
            if (CmbHandSource.SelectedIndex != 2) CmbHandSource.SelectedIndex = 2; // camera hand model
            if (_cam == null)
            {
                // the eye tracker's frames flow once 3D runs: wait for them, then use that shared camera (no conflict with eye tracking)
                for (int i = 0; i < 20 && _handMediaOn && !OdySee.Camera.SrTrackerCamera.IsLive(); i++) await Task.Delay(250);
                if (!_handMediaOn) return;
                if (!OdySee.Camera.SrTrackerCamera.IsLive()) { Log("hand control: the eye tracker camera is not delivering frames; hand control needs 3D with eye tracking on"); return; }
                CamRescan_Click(null, null);
                int si = _cams.FindIndex(c => c.IsSharedTracker);
                if (si < 0) { Log("hand control: shared tracker camera not found"); return; }
                CmbCamera.SelectedIndex = si;
                CamStart_Click(null, null);
                _handMediaCam = true;
            }
            ChkHandCursor.IsChecked = true;
            Log($"hand control on for the {who}: point with index finger and thumb, pinch to click, hold the pinch to drag");
        }

        private void HandMediaStop()
        {
            if (!_handMediaOn) return;
            _handMediaOn = false;
            ChkHandCursor.IsChecked = _handPrevCursor;
            if (_handMediaCam) { _handMediaCam = false; if (_cam != null) StopCamera(); }
            if (CmbHandSource.SelectedIndex != _handPrevSource) CmbHandSource.SelectedIndex = _handPrevSource;
            var (l, t, w, h) = OdySee.Hands.SendInputCursor.VirtualScreen();
            _handEngine.ScreenLeft = l; _handEngine.ScreenTop = t; _handEngine.ScreenWidth = w; _handEngine.ScreenHeight = h;
            Log("hand control off");
        }

        private void HandMedia_Changed(object sender, RoutedEventArgs e)
        {
            if (!_playerInit) return;
            _cfg.HandControlMedia = ChkHandMedia.IsChecked == true; _cfg.Save();
            if (!_cfg.HandControlMedia) HandMediaStop();
        }
    }
}
