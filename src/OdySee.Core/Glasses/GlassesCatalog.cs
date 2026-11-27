using System;
using System.Collections.Generic;
using System.Linq;

namespace OdySee.Glasses
{
    public enum ImuAccess { None, OpenProtocol, VendorSdkOrOpenTrack }

    /// <summary>A family of display glasses OdySee knows (USB-C DisplayPort glasses showing a virtual screen).</summary>
    public sealed class GlassesModel
    {
        public string Vendor, Name;
        /// <summary>Substrings of the monitor's EDID name / manufacturer that identify it (case-insensitive).</summary>
        public string[] EdidMatch;
        public ushort UsbVid;
        /// <summary>Per-eye panel resolution.</summary>
        public int EyeWidth = 1920, EyeHeight = 1080;
        /// <summary>Diagonal field of view in degrees (used for the virtual screen).</summary>
        public double DiagonalFov = 46;
        public ImuAccess Imu;
        public string ThreeDHint;
        public override string ToString() => Vendor + " " + Name;
    }

    /// <summary>A glasses display found on this PC.</summary>
    public sealed class DetectedGlasses
    {
        public GlassesModel Model;
        public string Monitor;      // \\.\DISPLAYn (null if only the USB device was seen)
        public string Evidence;
        public bool UsbImuPresent;
        public override string ToString() => $"{Model}{(Monitor != null ? " on " + Monitor.Replace(@"\\.\", "") : " (USB only, display not active)")}";
    }

    /// <summary>
    /// Known glasses and how to use them: all of them show a side-by-side 3D picture when switched to their 3D mode
    /// (usually 3840×1080 = full SBS, one 1920×1080 image per eye), so OdySee's 2D→3D output just needs to go full screen
    /// on that display. Head sensors: XREAL Air family via its open HID protocol; RayNeo, VITURE, Rokid only through
    /// closed vendor SDKs, so OdySee takes their pose (and webcam 6DoF) over the OpenTrack UDP protocol.
    /// </summary>
    public static class GlassesCatalog
    {
        public static readonly GlassesModel[] Models =
        {
            new GlassesModel { Vendor = "XREAL", Name = "Air / Air 2 / Air 2 Pro / Air 2 Ultra", EdidMatch = new[] { "xreal", "nreal" }, UsbVid = XrealAir.Vid, DiagonalFov = 46, Imu = ImuAccess.OpenProtocol,
                ThreeDHint = "OdySee can switch it to 3D SBS (3840×1080) over USB; or hold the brightness-up button for ~6 s" },
            new GlassesModel { Vendor = "XREAL", Name = "One / One Pro", EdidMatch = new[] { "xreal one" }, UsbVid = XrealAir.Vid, DiagonalFov = 50, Imu = ImuAccess.VendorSdkOrOpenTrack,
                ThreeDHint = "switch to 3D in the glasses' menu; disable its own anchor/stabiliser when OdySee anchors the screen" },
            new GlassesModel { Vendor = "RayNeo", Name = "Air 2 / 2s / 3s / Pro", EdidMatch = new[] { "rayneo", "nxtwear", "tcl" }, DiagonalFov = 46, Imu = ImuAccess.VendorSdkOrOpenTrack,
                ThreeDHint = "switch to 3D (SBS) with the glasses' 3D button / menu" },
            new GlassesModel { Vendor = "VITURE", Name = "One / Pro / Luma", EdidMatch = new[] { "viture" }, DiagonalFov = 43, Imu = ImuAccess.VendorSdkOrOpenTrack,
                ThreeDHint = "press the 3D (SBS) button on the glasses" },
            new GlassesModel { Vendor = "Rokid", Name = "Max / Air", EdidMatch = new[] { "rokid" }, UsbVid = 0x04d2, DiagonalFov = 50, Imu = ImuAccess.VendorSdkOrOpenTrack,
                ThreeDHint = "switch to 3D in the glasses' settings" },
        };

        /// <summary>The generic profile for "treat this monitor as glasses".</summary>
        public static GlassesModel Generic => new GlassesModel { Vendor = "Generic", Name = "SBS display glasses", DiagonalFov = 45, Imu = ImuAccess.VendorSdkOrOpenTrack, ThreeDHint = "switch the glasses to their 3D / SBS mode" };

        public static GlassesModel MatchMonitor(string friendlyName, string manufacturerId)
        {
            string s = ((friendlyName ?? "") + " " + (manufacturerId ?? "")).ToLowerInvariant();
            return Models.FirstOrDefault(m => m.EdidMatch.Any(e => s.Contains(e)));
        }

        /// <summary>Glasses on this PC: displays by EDID name, plus XREAL by USB even when its display is off.</summary>
        public static List<DetectedGlasses> Detect()
        {
            var list = new List<DetectedGlasses>();
            try
            {
                foreach (var m in OdySee.Displays.MonitorIdentity.Enumerate())
                {
                    var model = MatchMonitor(m.FriendlyName, m.ManufacturerId);
                    if (model != null) list.Add(new DetectedGlasses { Model = model, Monitor = m.AdapterDevice, Evidence = "EDID " + m });
                }
            }
            catch { }
            try
            {
                if (XrealAir.IsPresent(out string name))
                {
                    var hit = list.FirstOrDefault(g => g.Model.Vendor == "XREAL");
                    if (hit != null) { hit.UsbImuPresent = true; hit.Evidence += " · USB " + name; }
                    else list.Add(new DetectedGlasses { Model = Models[0], UsbImuPresent = true, Evidence = "USB " + name });
                }
            }
            catch { }
            return list;
        }
    }
}
