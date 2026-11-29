using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OdySee.HubApp
{
    /// <summary>
    /// A still frame of a video file from the Windows thumbnail system (the same picture Explorer shows; no decoder of our own,
    /// no network). The 3D library uses it as the backdrop when TMDB has none. Side-by-side / top-bottom files are cropped to one eye.
    /// </summary>
    public static class VideoFrame
    {
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbmp); }
        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(string path, IntPtr bc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);

        /// <summary>BGRA frame about <paramref name="width"/> wide, or null (no thumbnail handler, file missing). <paramref name="format"/>: SBS | TB | null.</summary>
        public static (byte[] bgra, int w, int h)? Grab(string file, int width, string format = null, bool cropBars = true)
        {
            if (file == null || !File.Exists(file)) return null;
            // shell thumbnail handlers expect an STA thread; the library loads backdrops on worker threads
            (byte[], int, int)? r = null;
            var t = new Thread(() => r = GrabSta(file, width, format)) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA); t.Start();
            if (!t.Join(15000) || r == null) return null;
            // films in a 16:9 file carry black bars: remember them (for the background clip) and crop them off
            if (!cropBars) return r;
            var (px, w, h) = r.Value;
            float bars = DetectBars(px, w, h);
            if (!BarsCache.TryGetValue(file, out var old) || old != bars) { BarsCache[file] = bars; s_barsDirty = true; }
            int cut = (int)(bars * h);
            if (cut <= 0) return r;
            int nh = h - 2 * cut; var o = new byte[w * nh * 4];
            Buffer.BlockCopy(px, cut * w * 4, o, 0, o.Length);
            return (o, w, nh);
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, float> BarsCache = LoadBars();
        private static volatile bool s_barsDirty;

        // kept between starts: measuring takes a shell thumbnail of every film, which made the film row wait about a minute on each
        // start for a library of ~1000 videos (a tester's report)
        private static string BarsFile => Path.Combine(MediaLibrary.Dir, "bars.json");

        private static System.Collections.Concurrent.ConcurrentDictionary<string, float> LoadBars()
        {
            var d = new System.Collections.Concurrent.ConcurrentDictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!Demo.On && File.Exists(BarsFile))
                    foreach (var kv in System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, float>>(File.ReadAllText(BarsFile)) ?? new()) d[kv.Key] = kv.Value;
            }
            catch { }
            return d;
        }

        /// <summary>Writes the measured bars when new ones came in (after the film rows are built).</summary>
        public static void SaveBars()
        {
            if (!s_barsDirty || Demo.On) return;
            s_barsDirty = false;
            try { Directory.CreateDirectory(MediaLibrary.Dir); File.WriteAllText(BarsFile, System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, float>(BarsCache))); } catch { }
        }

        /// <summary>Height of the black bar at the top and at the bottom of the film (fraction of one eye's picture height); 0 if none.</summary>
        public static float Bars(string file, string format = null)
        {
            if (file == null) return 0;
            if (BarsCache.TryGetValue(file, out var b)) return b;
            Grab(file, 640, format);
            return BarsCache.TryGetValue(file, out b) ? b : 0;
        }

        /// <summary>Letterbox bars: nearly black rows at top and bottom, about equal (a dark scene is not a letterbox), at most a quarter each.</summary>
        private static float DetectBars(byte[] px, int w, int h)
        {
            bool Dark(int y)
            {
                long sum = 0; int max = 0;
                for (int x = 0; x < w; x += 2) { int i = (y * w + x) * 4, l = (px[i] + 2 * px[i + 1] + px[i + 2]) >> 2; sum += l; if (l > max) max = l; }
                return sum / ((w + 1) / 2) < 14 && max < 48;
            }
            int top = 0, bottom = 0;
            while (top < h / 4 && Dark(top)) top++;
            while (bottom < h / 4 && Dark(h - 1 - bottom)) bottom++;
            if (top < h * 0.03 || bottom < h * 0.03 || Math.Abs(top - bottom) > h * 0.03 || top >= h / 4 || bottom >= h / 4) return 0;
            return (Math.Min(top, bottom) + 1) / (float)h;                    // one row more: the soft edge of the bar
        }

        private static (byte[] bgra, int w, int h)? GrabSta(string file, int width, string format)
        {
            IntPtr hbmp = IntPtr.Zero;
            try
            {
                SHCreateItemFromParsingName(file, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var f);
                // SIIGBF_THUMBNAILONLY (0x8) | SIIGBF_BIGGERSIZEOK (0x1): a real frame, never the file-type icon
                if (f.GetImage(new SIZE { cx = width, cy = width }, 0x8 | 0x1, out hbmp) != 0 || hbmp == IntPtr.Zero) return null;
                var src = Imaging.CreateBitmapSourceFromHBitmap(hbmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                BitmapSource bs = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                if (format == "SBS") bs = new CroppedBitmap(bs, new Int32Rect(0, 0, bs.PixelWidth / 2, bs.PixelHeight));
                else if (format == "TB") bs = new CroppedBitmap(bs, new Int32Rect(0, 0, bs.PixelWidth, bs.PixelHeight / 2));
                int w = bs.PixelWidth, h = bs.PixelHeight;
                if (w < 32 || h < 32) return null;
                var px = new byte[w * h * 4];
                bs.CopyPixels(px, w * 4, 0);
                for (int i = 3; i < px.Length; i += 4) px[i] = 255;                 // thumbnails can carry an empty alpha channel
                if (format == "SBS") { var o = Stretch(px, w, h, w * 2, h); return (o, w * 2, h); }   // back to the film's shape
                if (format == "TB") { var o = Stretch(px, w, h, w, h * 2); return (o, w, h * 2); }
                return (px, w, h);
            }
            catch { return null; }
            finally { if (hbmp != IntPtr.Zero) DeleteObject(hbmp); }
        }

        /// <summary>A frame cropped to a 2:3 poster (the middle of the picture), for tiles without a TMDB poster.</summary>
        public static (byte[] bgra, int w, int h)? Poster(string file, string format = null)
        {
            var f = Grab(file, 640, format);
            if (f == null) return null;
            var (px, w, h) = f.Value;
            int cw = Math.Min(w, h * 2 / 3), ch = Math.Min(h, cw * 3 / 2), x0 = (w - cw) / 2, y0 = (h - ch) / 2;
            var o = new byte[cw * ch * 4];
            for (int y = 0; y < ch; y++) Buffer.BlockCopy(px, ((y0 + y) * w + x0) * 4, o, y * cw * 4, cw * 4);
            return (o, cw, ch);
        }

        /// <summary>Nearest-neighbour stretch (half-width / half-height 3D frames back to full size).</summary>
        private static byte[] Stretch(byte[] s, int w, int h, int dw, int dh)
        {
            var o = new byte[dw * dh * 4];
            for (int y = 0; y < dh; y++)
                for (int x = 0; x < dw; x++)
                    Buffer.BlockCopy(s, ((y * h / dh) * w + x * w / dw) * 4, o, (y * dw + x) * 4, 4);
            return o;
        }
    }
}
