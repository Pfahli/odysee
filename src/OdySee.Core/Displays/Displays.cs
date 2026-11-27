using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using OdySee.Proxy;
using OdySee.Sr;

namespace OdySee.Displays
{
    /// <summary>Where a LeiaSR runtime is installed and who shipped it.</summary>
    public sealed class SrRuntimeInfo
    {
        public string BinDir;
        public string Vendor;   // "Leia/Samsung", "Acer", "Registry"
        public string Version;  // SRService.exe file version if present
        public override string ToString() => $"{Vendor} SR runtime {Version ?? "?"} at {BinDir}";
    }

    /// <summary>Finds SR runtimes from every vendor (removes the hard-coded per-vendor paths of TrueGame / Samsung Hub).</summary>
    public static class SrRuntimeLocator
    {
        public static readonly (string vendor, string dir)[] KnownLocations =
        {
            ("Leia/Samsung", @"C:\Program Files\LeiaSR\Platform\bin"),
            ("Acer", @"C:\Program Files\Acer\SpatialLabs\Platform\bin"),
        };

        public static List<SrRuntimeInfo> FindAll()
        {
            var list = new List<SrRuntimeInfo>();
            void Add(string vendor, string dir)
            {
                if (string.IsNullOrEmpty(dir) || !File.Exists(Path.Combine(dir, "SimulatedRealityCore.dll"))) return;
                if (list.Any(r => string.Equals(Path.GetFullPath(r.BinDir).TrimEnd('\\'), Path.GetFullPath(dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) return;
                string svc = Path.Combine(dir, "SRService.exe");
                string ver = null;
                try { if (File.Exists(svc)) ver = System.Diagnostics.FileVersionInfo.GetVersionInfo(svc).FileVersion; } catch { }
                list.Add(new SrRuntimeInfo { BinDir = dir, Vendor = vendor, Version = ver });
            }
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Dimenco\Simulated Reality"))
                {
                    var v = k?.GetValue(null) as string;
                    if (!string.IsNullOrEmpty(v)) Add("Registry", Path.Combine(v, "bin"));
                }
            }
            catch { }
            foreach (var (vendor, dir) in KnownLocations) Add(vendor, dir);
            return list;
        }

        public static SrRuntimeInfo Find() => FindAll().FirstOrDefault();
    }

    /// <summary>A currently attached monitor: PnP id from EnumDisplayDevices, name from the EDID in the registry.</summary>
    public sealed class MonitorIdentity
    {
        public string ManufacturerId;   // 3-letter PnP id: SAM, ACR, LEN …
        public string ProductCode;      // 4 hex digits, e.g. E046
        public string FriendlyName;     // EDID descriptor 0xFC
        public string AdapterDevice;    // \\.\DISPLAY1
        public string DeviceId;         // MONITOR\SAME046\{...}\0001
        public override string ToString() => $"{ManufacturerId}{ProductCode} '{FriendlyName}' on {AdapterDevice}";

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern bool EnumDisplayDevicesW(string device, uint index, ref DISPLAY_DEVICE dd, uint flags);

        public static List<MonitorIdentity> Enumerate()
        {
            var list = new List<MonitorIdentity>();
            var ad = new DISPLAY_DEVICE { cb = System.Runtime.InteropServices.Marshal.SizeOf<DISPLAY_DEVICE>() };
            for (uint a = 0; EnumDisplayDevicesW(null, a, ref ad, 0); a++)
            {
                var md = new DISPLAY_DEVICE { cb = ad.cb };
                for (uint m = 0; EnumDisplayDevicesW(ad.DeviceName, m, ref md, 0); m++)
                {
                    const int ACTIVE = 1;
                    if ((md.StateFlags & ACTIVE) == 0) continue;
                    var parts = (md.DeviceID ?? "").Split('\\');   // MONITOR\SAME046\{guid}\0001
                    if (parts.Length < 2 || parts[1].Length < 7) continue;
                    string pnp = parts[1];
                    list.Add(new MonitorIdentity
                    {
                        ManufacturerId = pnp.Substring(0, 3),
                        ProductCode = pnp.Substring(3),
                        FriendlyName = EdidName(pnp) ?? md.DeviceString,
                        AdapterDevice = ad.DeviceName,
                        DeviceId = md.DeviceID,
                    });
                }
            }
            return list;
        }

        /// <summary>Reads the monitor name (descriptor tag 0xFC) from any cached EDID for this PnP id.</summary>
        public static string EdidName(string pnpId)
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY\" + pnpId))
                {
                    if (k == null) return null;
                    foreach (var inst in k.GetSubKeyNames())
                        using (var p = k.OpenSubKey(inst + @"\Device Parameters"))
                        {
                            if (!(p?.GetValue("EDID") is byte[] e) || e.Length < 128) continue;
                            for (int d = 54; d <= 108; d += 18)
                                if (e[d] == 0 && e[d + 1] == 0 && e[d + 3] == 0xFC)
                                    return System.Text.Encoding.ASCII.GetString(e, d + 5, 13).Split('\n')[0].Trim();
                        }
                }
            }
            catch { }
            return null;
        }
    }

    [Flags]
    public enum DisplayCapabilities { None = 0, Toggle3D = 1, StatusNotifications = 2, LensHint = 4, Ddc = 8 }

    /// <summary>Device-agnostic view of a glasses-free 3D display.</summary>
    public interface IStereoDisplay : IDisposable
    {
        string Name { get; }
        string Vendor { get; }
        DisplayCapabilities Capabilities { get; }
        /// <summary>True when the display (or its control channel) answers.</summary>
        Task<bool> IsReadyAsync();
        /// <summary>Requests 3D on/off. Returns the confirmed state or null if unknown.</summary>
        Task<bool?> Set3DAsync(bool on);
        /// <summary>Human-readable reasons 3D is currently blocked (PIP, portrait, wrong input …). Empty = none known.</summary>
        IReadOnlyList<string> Blockers { get; }
    }

    /// <summary>Samsung Odyssey 3D: 3D flag over the MTK bus, with status notifications. Optionally also the SR lens hint.</summary>
    public sealed class OdysseyDisplay : IStereoDisplay
    {
        private readonly ProxyClient _proxy;
        private SrPlatform _sr;
        public bool AlsoUseLensHint { get; set; }

        public OdysseyDisplay(string nodeName = "OdySeeDisplay", bool startProxyIfMissing = true)
        {
            if (startProxyIfMissing && !HubInstallation.ProxyRunning && HubInstallation.ProxyExe != null) HubInstallation.StartProxy();
            _proxy = new ProxyClient(nodeName);
        }

        public string Name => "Samsung Odyssey 3D";
        public string Vendor => "Samsung";
        public DisplayCapabilities Capabilities => DisplayCapabilities.Toggle3D | DisplayCapabilities.StatusNotifications | DisplayCapabilities.Ddc
                                                  | (SrPlatform.IsAvailable ? DisplayCapabilities.LensHint : 0);
        public ProxyClient Proxy => _proxy;

        public async Task<bool> IsReadyAsync() => await _proxy.CheckDeviceAsync().ConfigureAwait(false) == true;

        public async Task<bool?> Set3DAsync(bool on)
        {
            if (AlsoUseLensHint && SrPlatform.IsAvailable)
            {
                try { _sr ??= new SrPlatform(); if (on) _sr.EnableLens(); else _sr.DisableLens(); } catch { }
            }
            return await _proxy.Set3DAsync(on).ConfigureAwait(false);
        }

        public IReadOnlyList<string> Blockers
        {
            get
            {
                var s = _proxy.State; var b = new List<string>();
                if (s.UsbPresent == false || s.DeviceResponding == false) b.Add("Monitor USB link down: connect the USB upstream cable / wake the monitor");
                if (s.Pip == true) b.Add("PIP/PBP is on");
                if (s.Pivot == true) b.Add("Monitor is in portrait (pivot)");
                if (s.Source3DCapable == false) b.Add("Current input is not the 3D input (or not 3840x2160)");
                if (s.FirmwareUpdatePending == true) b.Add("Firmware update pending");
                return b;
            }
        }

        public void Dispose() { _sr?.Dispose(); _proxy.Dispose(); }
    }

    /// <summary>Any LeiaSR display: 3D via the SR platform's switchable lens hint (Acer SpatialLabs, Lenovo, …).</summary>
    public sealed class GenericSrDisplay : IStereoDisplay
    {
        private SrPlatform _sr;
        private readonly string _vendor;
        public GenericSrDisplay(string vendor = "LeiaSR") { _vendor = vendor; }
        public string Name => _vendor + " LeiaSR display";
        public string Vendor => _vendor;
        public DisplayCapabilities Capabilities => DisplayCapabilities.LensHint;
        public Task<bool> IsReadyAsync() => Task.FromResult(SrPlatform.IsAvailable);
        public Task<bool?> Set3DAsync(bool on)
        {
            if (!SrPlatform.IsAvailable) return Task.FromResult<bool?>(null);
            _sr ??= new SrPlatform();
            if (on) _sr.EnableLens(); else _sr.DisableLens();
            return Task.FromResult<bool?>(null); // no confirmation channel
        }
        public IReadOnlyList<string> Blockers => SrPlatform.IsAvailable ? Array.Empty<string>() : new[] { "No LeiaSR runtime installed" };
        public void Dispose() => _sr?.Dispose();
    }

    public static class DisplayDetector
    {
        /// <summary>Picks the best backend for the attached hardware. Odyssey if Samsung's proxy/Hub exists, else generic SR.</summary>
        public static IStereoDisplay Detect()
        {
            var mons = MonitorIdentity.Enumerate();
            bool samsung = mons.Any(m => m.ManufacturerId == "SAM") && HubInstallation.ProxyExe != null;
            if (samsung) return new OdysseyDisplay();
            var acer = mons.Any(m => m.ManufacturerId == "ACR");
            return new GenericSrDisplay(acer ? "Acer" : "LeiaSR");
        }
    }
}
