using System.IO;
using System.Runtime.InteropServices;

namespace OdySee.HubApp
{
    /// <summary>
    /// What a video file is, without decoding it ourselves: picture size and length from the Windows property system (the same
    /// values Explorer shows), and whether it is side-by-side or top / bottom 3D from a frame (the two halves of a 3D frame are
    /// almost the same picture; the halves of a 2D frame are not).
    /// </summary>
    public static class MediaProbe
    {
        public sealed class Result { public int Width, Height; public double Seconds; public string Format3D; }   // Format3D: SBS | TB | "" (2D) | null (unsure)

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }
        [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Fmt; public uint Pid; }
        [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropVariant { [FieldOffset(0)] public ushort Vt; [FieldOffset(8)] public uint U4; [FieldOffset(8)] public ulong U8; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHGetPropertyStoreFromParsingName(string path, IntPtr bc, int flags, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

        private static readonly Guid FmtVideo = new("64440491-4C8B-11D1-8B70-080036B11A03"), FmtMedia = new("64440490-4C8B-11D1-8B70-080036B11A03");

        public static Result Probe(string file)
        {
            var r = new Result();
            if (file == null || !File.Exists(file)) return r;
            try
            {
                SHGetPropertyStoreFromParsingName(file, IntPtr.Zero, 0, typeof(IPropertyStore).GUID, out var ps);
                r.Width = (int)U4(ps, FmtVideo, 3); r.Height = (int)U4(ps, FmtVideo, 4);     // System.Video.FrameWidth / FrameHeight
                r.Seconds = U8(ps, FmtMedia, 3) / 1e7;                                         // System.Media.Duration (100 ns)
                Marshal.ReleaseComObject(ps);
            }
            catch { }
            // a picture a fifth into the film (its first frames are often black, a logo or the titles), else the shell's thumbnail
            var f = OdySee.Media.VideoFrameAt.Grab(file, 0.2, 640) ?? VideoFrame.Grab(file, 640, null, cropBars: false);   // the whole frame: both halves as they are
            if (f != null) r.Format3D = Detect3D(f.Value.bgra, f.Value.w, f.Value.h, r.Width > 0 && r.Height > 0 ? r.Width / (double)r.Height : 0);
            return r;
        }

        private static uint U4(IPropertyStore ps, Guid fmt, uint pid) { var k = new PropertyKey { Fmt = fmt, Pid = pid }; return ps.GetValue(ref k, out var v) == 0 && v.Vt == 19 ? v.U4 : 0; }
        private static ulong U8(IPropertyStore ps, Guid fmt, uint pid) { var k = new PropertyKey { Fmt = fmt, Pid = pid }; return ps.GetValue(ref k, out var v) == 0 && v.Vt == 21 ? v.U8 : 0; }

        /// <summary>
        /// SBS / TB / "" (2D) / null (cannot tell: a dark or flat frame). Compares the halves on a small grey picture, allowing a few
        /// pixels of horizontal shift (the two eyes see the scene from slightly different places).
        /// </summary>
        public static string Detect3D(byte[] px, int w, int h, double fileAspect)
        {
            if (fileAspect > 3.0) return "SBS";                       // full side by side (3840x1080 and alike)
            const int GW = 128, GH = 72;
            var g = new float[GW * GH];
            for (int y = 0; y < GH; y++)
                for (int x = 0; x < GW; x++)
                {
                    int sx = x * w / GW, sy = y * h / GH, i = (sy * w + sx) * 4;
                    g[y * GW + x] = (px[i] + 2 * px[i + 1] + px[i + 2]) / 4f;
                }
            float mean = g.Average(), contrast = g.Average(v => Math.Abs(v - mean));
            if (contrast < 6) return null;                           // too dark / too flat to judge
            float Diff(int ax, int ay, int bx, int by, int hw, int hh)
            {
                float best = float.MaxValue;
                for (int s = -4; s <= 4; s++)
                {
                    double sum = 0; int n = 0;
                    for (int y = 2; y < hh - 2; y++)
                        for (int x = 6; x < hw - 6; x++) { sum += Math.Abs(g[(ay + y) * GW + ax + x] - g[(by + y) * GW + bx + x + s]); n++; }
                    best = Math.Min(best, (float)(sum / n));
                }
                return best / contrast;
            }
            float sbs = Diff(0, 0, GW / 2, 0, GW / 2, GH), tb = Diff(0, 0, 0, GH / 2, GW, GH / 2);
            if (sbs < 0.28f && sbs < tb * 0.6f) return "SBS";
            if (tb < 0.28f && tb < sbs * 0.6f) return "TB";
            if (sbs > 0.5f && tb > 0.5f) return "";
            return null;
        }
    }
}
