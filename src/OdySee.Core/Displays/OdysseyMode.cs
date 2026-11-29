using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace OdySee.Displays
{
    /// <summary>
    /// The attached Samsung Odyssey 3D: which Windows display it is, its current mode in real pixels (not scaled by the
    /// Windows zoom) and its output index on its graphics card, for games that store a resolution and an output
    /// (GTA V's settings.xml): the SR weaver only weaves a picture that has the monitor's own resolution.
    /// </summary>
    public static class OdysseyMode
    {
        public static bool IsOdyssey(MonitorIdentity m) =>
            m.ManufacturerId == "SAM" && (string.Equals(m.ProductCode, "7860", StringComparison.OrdinalIgnoreCase)
                || (m.FriendlyName ?? "").Contains("G90XF") || (m.FriendlyName ?? "").Contains("Odyssey 3D"));

        /// <summary>The Odyssey's Windows display (\\.\DISPLAY1), or null when none is attached.</summary>
        public static string Device()
        {
            try { return MonitorIdentity.Enumerate().FirstOrDefault(IsOdyssey)?.AdapterDevice; } catch { return null; }
        }

        /// <summary>Current mode of a display in real pixels; zeros when unknown.</summary>
        public static (int w, int h, int hz) Mode(string device)
        {
            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            return device != null && EnumDisplaySettingsW(device, -1, ref dm) ? (dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency) : (0, 0, 0);
        }

        /// <summary>
        /// The display's (adapter, output) index the way DirectX counts them: graphics cards in order, and on a card the displays
        /// attached to the desktop in Windows' order. (-1, -1) when the display is not found.
        /// </summary>
        public static (int adapter, int output) OutputIndex(string device)
        {
            var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            var cards = new List<string>();
            var perCard = new Dictionary<string, int>();
            for (uint i = 0; EnumDisplayDevicesW(null, i, ref dd, 0); i++)
            {
                const int AttachedToDesktop = 1;
                if ((dd.StateFlags & AttachedToDesktop) == 0) continue;
                string card = dd.DeviceString ?? "";               // the graphics card's name: displays of one card share it
                if (!cards.Contains(card)) cards.Add(card);
                int output = perCard.TryGetValue(card, out var n) ? n : 0;
                perCard[card] = output + 1;
                if (string.Equals(dd.DeviceName, device, StringComparison.OrdinalIgnoreCase)) return (cards.IndexOf(card), output);
            }
            return (-1, -1);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra; public int dmFields;
            public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels; public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string device, int mode, ref DEVMODE dm);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevicesW(string device, uint index, ref DISPLAY_DEVICE dd, uint flags);
    }
}
