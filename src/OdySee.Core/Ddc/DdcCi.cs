using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace OdySee.Ddc
{
    /// <summary>Well-known MCCS VCP codes. The Odyssey 3D firmware (M-F9027GCZA) advertises the ones marked ★ (docs/re/04-firmware.md).</summary>
    public static class Vcp
    {
        public const byte Degauss_NewControlValue = 0x02; // ★
        public const byte RestoreFactoryDefaults = 0x04;  // ★
        public const byte RestoreLuminanceContrast = 0x05;// ★
        public const byte RestoreColor = 0x08;            // ★
        public const byte Brightness = 0x10;              // ★
        public const byte Contrast = 0x12;                // ★
        public const byte ColorPreset = 0x14;             // ★ values 05 08 0B 0C
        public const byte RedGain = 0x16, GreenGain = 0x18, BlueGain = 0x1A; // ★
        public const byte ActiveControl = 0x52;           // ★
        public const byte InputSource = 0x60;             // ★ values 0F (DP1) 11 (HDMI1) 12 (HDMI2)
        public const byte HorizontalFrequency = 0xAC, VerticalFrequency = 0xAE; // ★
        public const byte FlatPanelSubPixelLayout = 0xB2; // ★
        public const byte DisplayTechnologyType = 0xB6;   // ★
        public const byte ApplicationEnableKey = 0xC6;    // ★
        public const byte DisplayControllerType = 0xC8;   // ★
        public const byte DisplayFirmwareLevel = 0xC9;    // ★
        public const byte PowerMode = 0xD6;               // ★ 01 on, 04 off, 05 hard off
        public const byte DisplayApplication = 0xDC;      // ★ 00 02 03 05 (picture modes)
        public const byte VcpVersion = 0xDF;              // ★
        public const byte ManufacturerSpecificFD = 0xFD;  // ★ undocumented vendor code

        public static string Name(byte code)
        {
            switch (code)
            {
                case 0x02: return "New control value"; case 0x04: return "Restore factory defaults"; case 0x05: return "Restore luminance/contrast";
                case 0x08: return "Restore color"; case 0x10: return "Brightness"; case 0x12: return "Contrast"; case 0x14: return "Color preset";
                case 0x16: return "Red gain"; case 0x18: return "Green gain"; case 0x1A: return "Blue gain"; case 0x52: return "Active control";
                case 0x60: return "Input source"; case 0xAC: return "H frequency"; case 0xAE: return "V frequency"; case 0xB2: return "Sub-pixel layout";
                case 0xB6: return "Display technology"; case 0xC6: return "Application enable key"; case 0xC8: return "Controller type";
                case 0xC9: return "Firmware level"; case 0xD6: return "Power mode"; case 0xDC: return "Display application (picture mode)";
                case 0xDF: return "VCP version"; case 0xFD: return "Manufacturer specific (FD)";
                default: return code >= 0xE0 ? "Manufacturer specific" : "VCP 0x" + code.ToString("X2");
            }
        }
    }

    public sealed class VcpValue
    {
        public byte Code; public uint Current; public uint Maximum; public bool IsMomentary;
        public override string ToString() => $"0x{Code:X2} {Vcp.Name(Code)} = {Current} / {Maximum}";
    }

    /// <summary>Parsed MCCS capability string, e.g. <c>(prot(monitor)type(lcd)cmds(...)vcp(10 12 60(11 12 0F)...)mccs_ver(2.1))</c>.</summary>
    public sealed class Capabilities
    {
        public string Raw;
        public Dictionary<string, string> Sections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>VCP code → allowed discrete values (empty = continuous).</summary>
        public SortedDictionary<byte, List<byte>> VcpCodes = new SortedDictionary<byte, List<byte>>();
        public List<byte> Commands = new List<byte>();

        public static Capabilities Parse(string raw)
        {
            var c = new Capabilities { Raw = raw };
            if (string.IsNullOrEmpty(raw)) return c;
            string s = raw.Trim();
            if (s.StartsWith("(") && s.EndsWith(")")) s = s.Substring(1, s.Length - 2);
            int i = 0;
            while (i < s.Length)
            {
                int open = s.IndexOf('(', i); if (open < 0) break;
                string key = s.Substring(i, open - i).Trim();
                int depth = 0, j = open;
                for (; j < s.Length; j++) { if (s[j] == '(') depth++; else if (s[j] == ')' && --depth == 0) break; }
                string val = s.Substring(open + 1, Math.Max(0, j - open - 1));
                c.Sections[key] = val;
                i = j + 1;
            }
            foreach (var kv in c.Sections)
            {
                if (kv.Key.EndsWith("cmds", StringComparison.OrdinalIgnoreCase)) foreach (var b in Hexes(kv.Value)) c.Commands.Add(b);
            }
            string vcp; if (c.Sections.TryGetValue("vcp", out vcp)) ParseVcp(vcp, c.VcpCodes);
            return c;
        }

        private static IEnumerable<byte> Hexes(string s)
        {
            foreach (var t in s.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                if (byte.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b)) yield return b;
        }

        private static void ParseVcp(string s, SortedDictionary<byte, List<byte>> dst)
        {
            int i = 0; byte? last = null;
            while (i < s.Length)
            {
                char ch = s[i];
                if (char.IsWhiteSpace(ch)) { i++; continue; }
                if (ch == '(')
                {
                    int j = s.IndexOf(')', i); if (j < 0) j = s.Length;
                    if (last.HasValue) dst[last.Value].AddRange(Hexes(s.Substring(i + 1, j - i - 1)));
                    i = j + 1; continue;
                }
                int k = i; while (k < s.Length && !char.IsWhiteSpace(s[k]) && s[k] != '(') k++;
                if (byte.TryParse(s.Substring(i, k - i), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte code))
                { last = code; if (!dst.ContainsKey(code)) dst[code] = new List<byte>(); }
                i = k;
            }
        }
    }

    /// <summary>One physical monitor reachable via DDC/CI (Windows dxva2 "High-Level/Low-Level Monitor Configuration" API).</summary>
    public sealed class DdcMonitor : IDisposable
    {
        public IntPtr Handle { get; private set; }
        public string Description { get; }
        public string DeviceName { get; }   // e.g. \\.\DISPLAY1
        public int Index { get; }

        internal DdcMonitor(IntPtr h, string desc, string dev, int index) { Handle = h; Description = desc; DeviceName = dev; Index = index; }

        public override string ToString() => $"[{Index}] {DeviceName} '{Description}'";

        public string GetCapabilitiesString()
        {
            if (!N.GetCapabilitiesStringLength(Handle, out uint len) || len == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetCapabilitiesStringLength");
            var sb = new StringBuilder((int)len);
            if (!N.CapabilitiesRequestAndCapabilitiesReply(Handle, sb, len)) throw new Win32Exception(Marshal.GetLastWin32Error(), "CapabilitiesRequestAndCapabilitiesReply");
            return sb.ToString();
        }

        public Capabilities GetCapabilities() => Capabilities.Parse(GetCapabilitiesString());

        public VcpValue Get(byte code)
        {
            if (!N.GetVCPFeatureAndVCPFeatureReply(Handle, code, out uint type, out uint cur, out uint max))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "GetVCPFeature 0x" + code.ToString("X2"));
            return new VcpValue { Code = code, Current = cur, Maximum = max, IsMomentary = type == 0 };
        }

        public bool TryGet(byte code, out VcpValue v) { try { v = Get(code); return true; } catch { v = null; return false; } }

        public void Set(byte code, uint value)
        {
            if (!N.SetVCPFeature(Handle, code, value)) throw new Win32Exception(Marshal.GetLastWin32Error(), "SetVCPFeature 0x" + code.ToString("X2"));
        }

        public void SaveSettings() { N.SaveCurrentSettings(Handle); }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero) { N.DestroyPhysicalMonitor(Handle); Handle = IntPtr.Zero; }
        }

        /// <summary>Enumerates every physical monitor on every display.</summary>
        public static List<DdcMonitor> Enumerate()
        {
            var list = new List<DdcMonitor>();
            N.MonitorEnumProc cb = (IntPtr hMon, IntPtr hdc, IntPtr rect, IntPtr data) =>
            {
                var mi = new N.MONITORINFOEX { cbSize = Marshal.SizeOf<N.MONITORINFOEX>() };
                N.GetMonitorInfoW(hMon, ref mi);
                if (N.GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint n) && n > 0)
                {
                    var arr = new N.PHYSICAL_MONITOR[n];
                    if (N.GetPhysicalMonitorsFromHMONITOR(hMon, n, arr))
                        foreach (var pm in arr) list.Add(new DdcMonitor(pm.hPhysicalMonitor, pm.szPhysicalMonitorDescription, mi.szDevice, list.Count));
                }
                return true;
            };
            N.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            return list;
        }

        private static class N
        {
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct PHYSICAL_MONITOR { public IntPtr hPhysicalMonitor; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription; }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct MONITORINFOEX
            {
                public int cbSize; public int l, t, r, b; public int wl, wt, wr, wb; public uint dwFlags;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
            }

            public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);

            [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfoW(IntPtr hMon, ref MONITORINFOEX mi);
            [DllImport("dxva2.dll", SetLastError = true)] public static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMon, out uint n);
            [DllImport("dxva2.dll", SetLastError = true)] public static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMon, uint n, [Out] PHYSICAL_MONITOR[] arr);
            [DllImport("dxva2.dll", SetLastError = true)] public static extern bool DestroyPhysicalMonitor(IntPtr h);
            [DllImport("dxva2.dll", SetLastError = true)] public static extern bool GetCapabilitiesStringLength(IntPtr h, out uint len);
            [DllImport("dxva2.dll", SetLastError = true, CharSet = CharSet.Ansi)] public static extern bool CapabilitiesRequestAndCapabilitiesReply(IntPtr h, StringBuilder s, uint len);
            [DllImport("dxva2.dll", SetLastError = true)] public static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte code, out uint type, out uint cur, out uint max);
            [DllImport("dxva2.dll", SetLastError = true)] public static extern bool SetVCPFeature(IntPtr h, byte code, uint value);
            [DllImport("dxva2.dll", SetLastError = true)] public static extern bool SaveCurrentSettings(IntPtr h);
        }
    }
}
