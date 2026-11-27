using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace OdySee.Glasses
{
    public enum XrealDisplayMode : byte { Mirror1080p60 = 1, Sbs3D60 = 3, Sbs3D72 = 4, Mirror72 = 5, HalfSbs60 = 8, Sbs3D90 = 9, Mirror90 = 10, Mirror120 = 11 }

    /// <summary>
    /// XREAL (Nreal) Air / Air 2 / Air 2 Pro / Air 2 Ultra over USB HID, following the MIT-licensed reverse engineering in
    /// ar-drivers-rs (docs/13-glasses.md): VID 0x3318; IMU on HID interface 3 (Ultra: 2), MCU on interface 4 (Ultra: 0).
    /// IMU packets: 0xAA, CRC-32 (zlib) over [5..5+len), u16 len = data+3, u8 cmd, data. Start stream: cmd 0x19 [1].
    /// MCU packets: 0xFD, CRC-32, u16 len = data+17, u32 request id, u32 timestamp, u16 cmd, 5 reserved, data.
    /// Display mode: get 0x07, set 0x08 [mode]. IMU report: bytes 0,1 = 1,2; gyro/accel as i24 with per-report mul/div.
    /// Hardware check (XREAL Air, PID 0x0424, `odysee glasses`): HID interfaces 3–6 present, the start command is acknowledged
    /// (0xAA … cmd 0x19), reports arrive at 1000 Hz, gyro scale 4000/2^24 (±2000 °/s), accel 32/2^24 g, |a| ≈ 1 g at rest,
    /// drift after calibration ≈ 0.04 °/s. Not yet checked: axis signs while worn, display-mode switching.
    /// </summary>
    public sealed class XrealAir : IHeadPoseSource
    {
        public const ushort Vid = 0x3318;
        public static readonly (ushort pid, string name, int imuIf, int mcuIf)[] Models =
        {
            (0x0424, "XREAL Air", 3, 4), (0x0428, "XREAL Air 2", 3, 4), (0x0432, "XREAL Air 2 Pro", 3, 4), (0x0426, "XREAL Air 2 Ultra", 2, 0),
        };

        private SafeFileHandle _imu, _mcu;
        private FileStream _imuStream, _mcuStream;
        private int _imuOut, _mcuOut, _imuIn;
        private Thread _thread;
        private volatile bool _stop;
        private readonly OrientationFusion _fusion = new OrientationFusion();
        private Quaternion _rest = Quaternion.Identity;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private long _reports;

        public string Name { get; private set; } = "XREAL Air";
        public bool IsAvailable { get; private set; }
        public string Status { get; private set; }
        public int Dof => 3;
        public long Reports => Interlocked.Read(ref _reports);
        public HeadPose Current => IsAvailable && _fusion.Calibrated
            ? new HeadPose(Quaternion.Normalize(Quaternion.Conjugate(_rest) * _fusion.Orientation), true, Vector3.Zero, false, _clock.Elapsed.TotalSeconds)
            : HeadPose.None;

        /// <summary>True if any XREAL Air family device is plugged in.</summary>
        public static bool IsPresent(out string name)
        {
            foreach (var p in Hid.Enumerate(Vid))
                foreach (var m in Models)
                    if (p.Pid == m.pid) { name = m.name; return true; }
            name = null; return false;
        }

        public static XrealAir Open()
        {
            var x = new XrealAir();
            try { x.Init(); } catch (Exception ex) { x.Status = ex.Message; x.Dispose(); x.IsAvailable = false; }
            return x;
        }

        private void Init()
        {
            var devs = Hid.Enumerate(Vid);
            foreach (var m in Models)
            {
                var imu = devs.Find(d => d.Pid == m.pid && d.Interface == m.imuIf);
                var mcu = devs.Find(d => d.Pid == m.pid && d.Interface == m.mcuIf);
                if (imu == null) continue;
                Name = m.name;
                (_imu, _imuIn, _imuOut) = Hid.Open(imu.Path);
                _imuStream = new FileStream(_imu, FileAccess.ReadWrite, 1, false);
                if (mcu != null) { int mcuIn; (_mcu, mcuIn, _mcuOut) = Hid.Open(mcu.Path); _mcuStream = new FileStream(_mcu, FileAccess.ReadWrite, 1, false); }
                ImuCommand(0x19, new byte[] { 1 }); // start the IMU stream
                IsAvailable = true; Status = "IMU streaming; keep the glasses still for 1 s (gyro calibration)";
                _thread = new Thread(ReadLoop) { IsBackground = true, Name = "XREAL IMU" };
                _thread.Start();
                return;
            }
            Status = "no XREAL Air found (VID 0x3318)";
        }

        // ------------------------------------------------------------------ packets
        public static uint Crc32(byte[] b, int offset, int count)
        {
            uint c = 0xFFFFFFFF;
            for (int i = offset; i < offset + count; i++)
            {
                c ^= b[i];
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320u : c >> 1;
            }
            return c ^ 0xFFFFFFFF;
        }

        public static byte[] BuildImuPacket(byte cmd, byte[] data)
        {
            var p = new byte[64];
            p[0] = 0xAA;
            int len = data.Length + 3;
            p[5] = (byte)len; p[6] = (byte)(len >> 8);
            p[7] = cmd;
            Array.Copy(data, 0, p, 8, data.Length);
            BitConverter.GetBytes(Crc32(p, 5, len)).CopyTo(p, 1);
            return p;
        }

        public static byte[] BuildMcuPacket(ushort cmd, byte[] data)
        {
            var p = new byte[64];
            p[0] = 0xFD;
            int len = data.Length + 17;
            p[5] = (byte)len; p[6] = (byte)(len >> 8);
            BitConverter.GetBytes(0x1337u).CopyTo(p, 7);   // request id
            p[15] = (byte)cmd; p[16] = (byte)(cmd >> 8);
            Array.Copy(data, 0, p, 22, data.Length);
            BitConverter.GetBytes(Crc32(p, 5, len)).CopyTo(p, 1);
            return p;
        }

        private static void Write(FileStream s, int outLen, byte[] packet)
        {
            var r = new byte[Math.Max(outLen, 65)];
            Array.Copy(packet, 0, r, 1, Math.Min(packet.Length, r.Length - 1)); // report id 0 first (Windows)
            s.Write(r, 0, outLen > 0 ? outLen : 65);
        }

        private void ImuCommand(byte cmd, byte[] data) => Write(_imuStream, _imuOut, BuildImuPacket(cmd, data));

        /// <summary>Switches the glasses' display mode (e.g. 3D side-by-side 3840×1080). Needs the MCU interface.</summary>
        public bool SetDisplayMode(XrealDisplayMode mode)
        {
            if (_mcuStream == null) { Status = "MCU interface not available"; return false; }
            try { Write(_mcuStream, _mcuOut, BuildMcuPacket(0x08, new[] { (byte)mode })); Status = "display mode → " + mode; return true; }
            catch (Exception ex) { Status = "display mode: " + ex.Message; return false; }
        }

        /// <summary>Parses one IMU report (without the HID report id). Returns false if it is not an IMU sample.</summary>
        public static bool ParseImu(byte[] d, int o, out Vector3 gyroRad, out Vector3 accel, out ulong timestamp)
        {
            gyroRad = default; accel = default; timestamp = 0;
            if (d.Length - o < 42 || d[o] != 1 || d[o + 1] != 2) return false;
            static int I24(byte[] b, int i) { int v = b[i] | (b[i + 1] << 8) | (b[i + 2] << 16); return (v << 8) >> 8; }
            timestamp = BitConverter.ToUInt64(d, o + 4);
            double gm = BitConverter.ToUInt16(d, o + 12), gd = BitConverter.ToUInt32(d, o + 14);
            double am = BitConverter.ToUInt16(d, o + 27), ad = BitConverter.ToUInt32(d, o + 29);
            if (gd == 0 || ad == 0) return false;
            double gx = I24(d, o + 18) * gm / gd, gy = I24(d, o + 21) * gm / gd, gz = I24(d, o + 24) * gm / gd;
            double ax = I24(d, o + 33) * am / ad, ay = I24(d, o + 36) * am / ad, az = I24(d, o + 39) * am / ad;
            const double R = Math.PI / 180;
            gyroRad = new Vector3((float)(-gx * R), (float)(gz * R), (float)(gy * R));       // RUB, as in ar-drivers-rs
            accel = new Vector3((float)(-ax * 9.81), (float)(az * 9.81), (float)(ay * 9.81));
            return true;
        }

        private void ReadLoop()
        {
            var buf = new byte[Math.Max(_imuIn, 65)];
            while (!_stop)
            {
                int n;
                try { n = _imuStream.Read(buf, 0, buf.Length); }
                catch (Exception ex) { if (!_stop) Status = "IMU read: " + ex.Message; break; }
                if (n <= 1) continue;
                if (ParseImu(buf, 1, out var g, out var a, out _)) // byte 0 = HID report id
                {
                    _fusion.Update(g, a, _clock.Elapsed.TotalSeconds);
                    if (Interlocked.Increment(ref _reports) == 1500) Status = "tracking";
                }
            }
        }

        public void Recenter() => _rest = _fusion.Orientation;

        public void Dispose()
        {
            _stop = true;
            try { if (_imuStream != null) ImuCommand(0x19, new byte[] { 0 }); } catch { }
            try { _imuStream?.Dispose(); } catch { }
            try { _mcuStream?.Dispose(); } catch { }
            _thread?.Join(500);
        }
    }

    /// <summary>Minimal HID device enumeration and opening (SetupAPI + hid.dll).</summary>
    public static class Hid
    {
        public sealed class Device { public string Path; public ushort Vid, Pid; public int Interface = -1; }

        private static readonly Guid HidGuid = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");
        [StructLayout(LayoutKind.Sequential)] private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
        [DllImport("setupapi.dll", SetLastError = true)] private static extern IntPtr SetupDiGetClassDevsW(ref Guid g, IntPtr enumerator, IntPtr parent, int flags);
        [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, int index, ref SP_DEVICE_INTERFACE_DATA d);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, int size, out int required, IntPtr devInfo);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
        [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, out HIDP_CAPS caps);
        [StructLayout(LayoutKind.Sequential)]
        private struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices, NumberOutputButtonCaps,
                NumberOutputValueCaps, NumberOutputDataIndices, NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        public static List<Device> Enumerate(ushort vid)
        {
            var list = new List<Device>();
            var g = HidGuid;
            IntPtr set = SetupDiGetClassDevsW(ref g, IntPtr.Zero, IntPtr.Zero, 0x12 /*PRESENT|DEVICEINTERFACE*/);
            if (set == new IntPtr(-1)) return list;
            try
            {
                var d = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d); i++)
                {
                    SetupDiGetDeviceInterfaceDetailW(set, ref d, IntPtr.Zero, 0, out int need, IntPtr.Zero);
                    IntPtr buf = Marshal.AllocHGlobal(need);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetailW(set, ref d, buf, need, out _, IntPtr.Zero)) continue;
                        string path = Marshal.PtrToStringUni(buf + 4);
                        var dev = ParsePath(path);
                        if (dev != null && dev.Vid == vid) list.Add(dev);
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return list;
        }

        /// <summary>Parses "\\?\hid#vid_3318&amp;pid_0424&amp;mi_03#…".</summary>
        public static Device ParsePath(string path)
        {
            if (path == null) return null;
            string p = path.ToLowerInvariant();
            int v = p.IndexOf("vid_"), q = p.IndexOf("pid_"), m = p.IndexOf("mi_");
            if (v < 0 || q < 0) return null;
            try
            {
                var dev = new Device { Path = path, Vid = Convert.ToUInt16(p.Substring(v + 4, 4), 16), Pid = Convert.ToUInt16(p.Substring(q + 4, 4), 16) };
                if (m >= 0) dev.Interface = Convert.ToInt32(p.Substring(m + 3, 2), 16);
                return dev;
            }
            catch { return null; }
        }

        public static (SafeFileHandle h, int inLen, int outLen) Open(string path)
        {
            var h = CreateFileW(path, 0xC0000000 /*READ|WRITE*/, 3, IntPtr.Zero, 3 /*OPEN_EXISTING*/, 0, IntPtr.Zero);
            if (h.IsInvalid) throw new IOException("cannot open " + path + " (" + Marshal.GetLastWin32Error() + ")");
            int inLen = 65, outLen = 65;
            if (HidD_GetPreparsedData(h, out var pd))
            {
                try { if (HidP_GetCaps(pd, out var caps) >= 0) { inLen = caps.InputReportByteLength; outLen = caps.OutputReportByteLength; } }
                finally { HidD_FreePreparsedData(pd); }
            }
            return (h, inLen, outLen);
        }
    }
}
