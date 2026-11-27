using System;
using System.Runtime.InteropServices;

namespace OdySee.Displays
{
    /// <summary>
    /// Is the Odyssey 3D's USB upstream cable connected? Without it LeiaSR has no eye-tracking camera: no weaving, the lens
    /// stays 2D (the picture just shows side by side). Checked through the present PnP devices (the tracker camera,
    /// USB\VID_04E8&amp;PID_20D7 / 20D8), so it costs no camera access and works while the tracker is running.
    /// </summary>
    public static class OdysseyUsb
    {
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_ID_List_SizeW(out uint len, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_ID_ListW(string filter, char[] buffer, uint len, uint flags);
        private const uint CM_GETIDLIST_FILTER_ENUMERATOR = 0x1, CM_GETIDLIST_FILTER_PRESENT = 0x100;

        /// <summary>True if the Odyssey's eye-tracking camera is on the USB bus; null if that cannot be determined.</summary>
        public static bool? Connected()
        {
            try
            {
                const uint flags = CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT;
                if (CM_Get_Device_ID_List_SizeW(out uint len, "USB", flags) != 0 || len == 0) return null;
                var buf = new char[len];
                if (CM_Get_Device_ID_ListW("USB", buf, len, flags) != 0) return null;
                foreach (var id in new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries))
                {
                    string u = id.ToUpperInvariant();
                    if (u.Contains("VID_04E8&PID_20D7") || u.Contains("VID_04E8&PID_20D8")) return true;
                }
                return false;
            }
            catch { return null; }
        }
    }
}
