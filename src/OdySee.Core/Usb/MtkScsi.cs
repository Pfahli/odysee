using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using OdySee.Native;

namespace OdySee.Usb
{
    /// <summary>Decoded 512-byte reply of the MTK vendor status command (CDB E9 60). docs/re/01-device-protocol.md §5.1.</summary>
    public sealed class MtkStatus
    {
        public bool PipOn, PivotOn, CurrentSourceSupports3D, ThreeDOn, FirmwareUpdatePending;
        public uint LatestNotificationId;
        public byte[] Raw;

        public static MtkStatus Parse(byte[] b)
        {
            if (b == null || b.Length < 9) throw new ArgumentException("status block needs ≥ 9 bytes");
            return new MtkStatus
            {
                PipOn = b[0] != 0,
                PivotOn = b[1] != 0,
                CurrentSourceSupports3D = b[2] != 0,
                ThreeDOn = b[3] != 0,
                LatestNotificationId = (uint)(b[4] << 24 | b[5] << 16 | b[6] << 8 | b[7]),
                FirmwareUpdatePending = b[8] != 0,
                Raw = b,
            };
        }

        public override string ToString() =>
            $"3D={(ThreeDOn ? "on" : "off")} src3D={CurrentSourceSupports3D} pip={PipOn} pivot={PivotOn} fwPending={FirmwareUpdatePending} notiId={LatestNotificationId}";
    }

    /// <summary>Builders for the two MediaTek vendor SCSI commands the proxy uses. Pure functions, no I/O.</summary>
    public static class MtkCommands
    {
        public const byte VendorOpcode = 0xE9;
        public const byte SubGetStatus = 0x60;
        public const byte SubSet3D = 0x61;
        public const int TransferLength = 0x200;

        /// <summary>E9 60 00 00 | 00 00 00 00 | 02 00 00 00 | 00 00 00 00, data IN 512 bytes.</summary>
        public static byte[] GetStatusCdb() => Cdb(SubGetStatus);

        /// <summary>E9 61 00 00 | 00 00 00 00 | 02 00 00 00 | 00 00 00 00, data OUT 512 bytes.</summary>
        public static byte[] Set3DCdb() => Cdb(SubSet3D);

        /// <summary>DATA OUT for set-3D: [0]=flag, [1..4]=00 00 00 D2, rest zero.</summary>
        public static byte[] Set3DData(bool on)
        {
            var d = new byte[TransferLength];
            d[0] = (byte)(on ? 1 : 0);
            d[1] = 0x00; d[2] = 0x00; d[3] = 0x00; d[4] = 0xD2;
            return d;
        }

        private static byte[] Cdb(byte sub)
        {
            var c = new byte[16];
            c[0] = VendorOpcode; c[1] = sub; c[8] = 0x02;
            return c;
        }
    }

    /// <summary>A storage-class device that might be the monitor's MTK USB function.</summary>
    public sealed class ScsiCandidate
    {
        public string DevicePath;
        public string Vendor, Product, Revision, Serial;
        public string BusType;
        public bool Removable;
        public override string ToString() => $"{DevicePath}  bus={BusType} vendor='{Vendor}' product='{Product}' rev='{Revision}'";
    }

    /// <summary>
    /// EXPERIMENTAL direct path: send the vendor CDBs with IOCTL_SCSI_PASS_THROUGH_DIRECT, skipping CLIBMTKUSB and the proxy.
    /// <para><b>Unverified on hardware.</b> The transport CLIBMTKUSB really uses is hidden by a packer. Only point this at the
    /// device that <see cref="Enumerate"/> shows as the monitor (USB bus, MediaTek/Samsung vendor string). Opcode 0xE9 is
    /// vendor-specific; sending it to an unrelated disk will most likely be rejected, but do not try it on drives that hold your data.</para>
    /// Needs administrator rights.
    /// </summary>
    public sealed class MtkScsiDevice : IDisposable
    {
        private const uint IOCTL_SCSI_PASS_THROUGH_DIRECT = 0x4D014;
        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400;
        private const byte SCSI_IOCTL_DATA_OUT = 0, SCSI_IOCTL_DATA_IN = 1;

        [StructLayout(LayoutKind.Sequential)]
        private struct SCSI_PASS_THROUGH_DIRECT
        {
            public ushort Length;
            public byte ScsiStatus, PathId, TargetId, Lun, CdbLength, SenseInfoLength, DataIn;
            public uint DataTransferLength, TimeOutValue;
            public IntPtr DataBuffer;
            public uint SenseInfoOffset;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] Cdb;
        }

        private IntPtr _h;
        public string DevicePath { get; }
        public byte LastScsiStatus { get; private set; }
        public byte[] LastSense { get; private set; }

        public MtkScsiDevice(string devicePath)
        {
            DevicePath = devicePath;
            _h = Win32.CreateFileW(devicePath, Win32.GENERIC_READ | Win32.GENERIC_WRITE, Win32.FILE_SHARE_READ | Win32.FILE_SHARE_WRITE,
                IntPtr.Zero, Win32.OPEN_EXISTING, 0, IntPtr.Zero);
            if (_h == Win32.INVALID_HANDLE_VALUE) throw new Win32Exception(Marshal.GetLastWin32Error(), "Open " + devicePath + " (admin required)");
        }

        public MtkStatus GetStatus()
        {
            var buf = new byte[MtkCommands.TransferLength];
            Execute(MtkCommands.GetStatusCdb(), buf, dataIn: true);
            return MtkStatus.Parse(buf);
        }

        public void Set3D(bool on) => Execute(MtkCommands.Set3DCdb(), MtkCommands.Set3DData(on), dataIn: false);

        /// <summary>Low-level pass-through. Returns the SCSI status byte (0 = GOOD).</summary>
        public byte Execute(byte[] cdb, byte[] data, bool dataIn, uint timeoutSec = 5)
        {
            const int senseLen = 32;
            int sptdSize = Marshal.SizeOf<SCSI_PASS_THROUGH_DIRECT>();
            int total = sptdSize + senseLen;
            IntPtr mem = Marshal.AllocHGlobal(total);
            // DataBuffer must be suitably aligned; HGlobal gives ≥ 8-byte alignment, which matches typical AlignmentMask (≤ 7).
            IntPtr dbuf = Marshal.AllocHGlobal(data.Length);
            try
            {
                if (!dataIn) Marshal.Copy(data, 0, dbuf, data.Length);
                else BusZero(dbuf, data.Length);
                var cdb16 = new byte[16]; Array.Copy(cdb, cdb16, Math.Min(16, cdb.Length));
                var s = new SCSI_PASS_THROUGH_DIRECT
                {
                    Length = (ushort)sptdSize,
                    CdbLength = (byte)Math.Min(16, cdb.Length),
                    SenseInfoLength = senseLen,
                    DataIn = dataIn ? SCSI_IOCTL_DATA_IN : SCSI_IOCTL_DATA_OUT,
                    DataTransferLength = (uint)data.Length,
                    TimeOutValue = timeoutSec,
                    DataBuffer = dbuf,
                    SenseInfoOffset = (uint)sptdSize,
                    Cdb = cdb16,
                };
                Marshal.StructureToPtr(s, mem, false);
                BusZero(mem + sptdSize, senseLen);
                if (!Win32.DeviceIoControl(_h, IOCTL_SCSI_PASS_THROUGH_DIRECT, mem, total, mem, total, out _, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "IOCTL_SCSI_PASS_THROUGH_DIRECT");
                var back = Marshal.PtrToStructure<SCSI_PASS_THROUGH_DIRECT>(mem);
                LastScsiStatus = back.ScsiStatus;
                LastSense = new byte[senseLen]; Marshal.Copy(mem + sptdSize, LastSense, 0, senseLen);
                if (dataIn) Marshal.Copy(dbuf, data, 0, data.Length);
                return back.ScsiStatus;
            }
            finally { Marshal.FreeHGlobal(mem); Marshal.FreeHGlobal(dbuf); }
        }

        private static void BusZero(IntPtr p, int n) { Marshal.Copy(new byte[n], 0, p, n); }

        /// <summary>Lists \\.\PhysicalDriveN and \\.\CdRomN with their storage descriptor (read-only, no admin needed).</summary>
        public static List<ScsiCandidate> Enumerate(int max = 32)
        {
            var list = new List<ScsiCandidate>();
            foreach (var prefix in new[] { @"\\.\PhysicalDrive", @"\\.\CdRom" })
                for (int i = 0; i < max; i++)
                {
                    var c = Describe(prefix + i);
                    if (c != null) list.Add(c);
                }
            return list;
        }

        private static readonly string[] BusTypes =
            { "Unknown", "SCSI", "ATAPI", "ATA", "1394", "SSA", "Fibre", "USB", "RAID", "iSCSI", "SAS", "SATA", "SD", "MMC", "Virtual", "FileBackedVirtual", "Spaces", "NVMe", "SCM", "UFS" };

        public static ScsiCandidate Describe(string path)
        {
            IntPtr h = Win32.CreateFileW(path, 0, Win32.FILE_SHARE_READ | Win32.FILE_SHARE_WRITE, IntPtr.Zero, Win32.OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == Win32.INVALID_HANDLE_VALUE) return null;
            IntPtr q = Marshal.AllocHGlobal(12), o = Marshal.AllocHGlobal(1024);
            try
            {
                BusZero(q, 12); // StorageDeviceProperty=0, PropertyStandardQuery=0
                if (!Win32.DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, q, 12, o, 1024, out int ret, IntPtr.Zero) || ret < 36)
                    return new ScsiCandidate { DevicePath = path, BusType = "?" };
                string Str(int off)
                {
                    int p = Marshal.ReadInt32(o, off);
                    if (p <= 0 || p >= ret) return null;
                    var sb = new StringBuilder();
                    for (int k = p; k < ret; k++) { byte ch = Marshal.ReadByte(o, k); if (ch == 0) break; sb.Append((char)ch); }
                    return sb.ToString().Trim();
                }
                int bus = Marshal.ReadInt32(o, 28);
                return new ScsiCandidate
                {
                    DevicePath = path,
                    Removable = Marshal.ReadByte(o, 10) != 0,
                    Vendor = Str(12), Product = Str(16), Revision = Str(20), Serial = Str(24),
                    BusType = bus >= 0 && bus < BusTypes.Length ? BusTypes[bus] : bus.ToString(),
                };
            }
            finally { Marshal.FreeHGlobal(q); Marshal.FreeHGlobal(o); Win32.CloseHandle(h); }
        }

        /// <summary>Heuristic: USB-attached and vendor/product mentions MediaTek/MTK/Samsung/Odyssey.</summary>
        public static bool LooksLikeMonitor(ScsiCandidate c)
        {
            if (c == null || c.BusType != "USB") return false;
            string s = ((c.Vendor ?? "") + " " + (c.Product ?? "")).ToUpperInvariant();
            return s.Contains("MTK") || s.Contains("MEDIATEK") || s.Contains("MSTAR") || s.Contains("ODYSSEY") || (s.Contains("SAMSUNG") && !s.Contains("SSD") && !s.Contains("PSSD"));
        }

        public void Dispose() { if (_h != IntPtr.Zero && _h != Win32.INVALID_HANDLE_VALUE) Win32.CloseHandle(_h); _h = IntPtr.Zero; }
    }
}
