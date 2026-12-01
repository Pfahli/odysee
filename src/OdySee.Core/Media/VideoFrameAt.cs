using System;
using System.IO;
using System.Runtime.InteropServices;

namespace OdySee.Media
{
    /// <summary>
    /// One picture from a video file at a chosen point (Media Foundation's source reader, decoded to BGRA on the CPU). Used to
    /// look at a film in its middle part rather than at its first frames, which are often black, a logo or the titles.
    /// </summary>
    public static unsafe class VideoFrameAt
    {
        private static readonly Guid MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
        private static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
        private static readonly Guid MF_MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        private static readonly Guid MF_PD_DURATION = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
        private static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00aa00389b71");
        private static readonly Guid MFVideoFormat_RGB32 = new("00000016-0000-0010-8000-00aa00389b71");
        private const uint FirstVideo = 0xFFFFFFFC, AllStreams = 0xFFFFFFFE, MediaSource = 0xFFFFFFFF, MF_VERSION = 0x00020070;

        [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
        [DllImport("mfplat.dll")] private static extern int MFShutdown();
        [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(out IntPtr attrs, uint initialSize);
        [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr type);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] private static extern int MFCreateSourceReaderFromURL(string url, IntPtr attrs, out IntPtr reader);

        [StructLayout(LayoutKind.Sequential)] private struct PropVariant { public ushort vt, r1, r2, r3; public long value; public long pad; }

        private static void** Vt(IntPtr p) => *(void***)p;
        private static void Release(IntPtr p) { if (p != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Vt(p)[2])(p); }
        // IMFAttributes
        private static int GetUINT32(IntPtr a, Guid k, out uint v) { uint t; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Vt(a)[7])(a, &k, &t); v = t; return hr; }
        private static int GetUINT64(IntPtr a, Guid k, out ulong v) { ulong t; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)Vt(a)[8])(a, &k, &t); v = t; return hr; }
        private static int SetUINT32(IntPtr a, Guid k, uint v) => ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Vt(a)[21])(a, &k, v);
        private static int SetGUID(IntPtr a, Guid k, Guid v) => ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Vt(a)[24])(a, &k, &v);
        // IMFSourceReader: 4 SetStreamSelection, 6 GetCurrentMediaType, 7 SetCurrentMediaType, 8 SetCurrentPosition, 9 ReadSample, 12 GetPresentationAttribute
        private static int SetStreamSelection(IntPtr r, uint s, bool on) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)Vt(r)[4])(r, s, on ? 1 : 0);
        private static int GetCurrentMediaType(IntPtr r, uint s, out IntPtr t) { IntPtr x; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vt(r)[6])(r, s, &x); t = x; return hr; }
        private static int SetCurrentMediaType(IntPtr r, uint s, IntPtr t) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Vt(r)[7])(r, s, IntPtr.Zero, t);
        private static int SetCurrentPosition(IntPtr r, long pos100ns)
        {
            Guid fmt = Guid.Empty; var pv = new PropVariant { vt = 20 /* VT_I8 */, value = pos100ns };
            return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, PropVariant*, int>)Vt(r)[8])(r, &fmt, &pv);
        }
        private static int ReadSample(IntPtr r, uint s, out uint flags, out long ts, out IntPtr sample)
        {
            uint a, f; long t; IntPtr x;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Vt(r)[9])(r, s, 0, &a, &f, &t, &x);
            flags = f; ts = t; sample = x; return hr;
        }
        private static long Duration(IntPtr r)
        {
            Guid k = MF_PD_DURATION; PropVariant pv;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, PropVariant*, int>)Vt(r)[12])(r, MediaSource, &k, &pv);
            return hr >= 0 && pv.vt == 21 /* VT_UI8 */ ? pv.value : 0;
        }
        // IMFSample::ConvertToContiguousBuffer (41); IMFMediaBuffer Lock (3) / Unlock (4)
        private static int Contiguous(IntPtr s, out IntPtr b) { IntPtr x; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vt(s)[41])(s, &x); b = x; return hr; }
        private static int Lock(IntPtr b, out IntPtr d, out uint len) { IntPtr x; uint m, c; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, uint*, uint*, int>)Vt(b)[3])(b, &x, &m, &c); d = x; len = c; return hr; }
        private static void Unlock(IntPtr b) => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Vt(b)[4])(b);

        /// <summary>
        /// The picture at <paramref name="fraction"/> of the file's length (0.2 = a fifth in), at most <paramref name="maxWidth"/>
        /// wide, as BGRA (opaque). Null when the file cannot be read this way (the caller falls back to the shell's thumbnail).
        /// </summary>
        public static (byte[] bgra, int w, int h)? Grab(string file, double fraction, int maxWidth = 960)
        {
            if (file == null || !File.Exists(file)) return null;
            if (MFStartup(MF_VERSION, 0) < 0) return null;
            IntPtr attrs = IntPtr.Zero, reader = IntPtr.Zero, rgb = IntPtr.Zero, cur = IntPtr.Zero;
            try
            {
                if (MFCreateAttributes(out attrs, 1) < 0) return null;
                SetUINT32(attrs, MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, 1);   // decode and convert to RGB32 in the reader
                if (MFCreateSourceReaderFromURL(file, attrs, out reader) < 0) return null;
                SetStreamSelection(reader, AllStreams, false); SetStreamSelection(reader, FirstVideo, true);
                if (MFCreateMediaType(out rgb) < 0) return null;
                SetGUID(rgb, MF_MT_MAJOR_TYPE, MFMediaType_Video); SetGUID(rgb, MF_MT_SUBTYPE, MFVideoFormat_RGB32);
                if (SetCurrentMediaType(reader, FirstVideo, rgb) < 0) return null;
                if (GetCurrentMediaType(reader, FirstVideo, out cur) < 0 || GetUINT64(cur, MF_MT_FRAME_SIZE, out ulong fs) < 0) return null;
                int w = (int)(fs >> 32), h = (int)(fs & 0xFFFFFFFF);
                int stride = GetUINT32(cur, MF_MT_DEFAULT_STRIDE, out uint st) >= 0 ? unchecked((int)st) : w * 4;
                if (w <= 0 || h <= 0) return null;
                long len = Duration(reader);
                if (len > 0) SetCurrentPosition(reader, (long)(len * Math.Clamp(fraction, 0, 0.95)));   // lands on the key frame before that point
                for (int tries = 0; tries < 60; tries++)
                {
                    if (ReadSample(reader, FirstVideo, out uint flags, out _, out IntPtr sample) < 0) return null;
                    if ((flags & 0x2) != 0) return null;   // end of the stream
                    if (sample == IntPtr.Zero) continue;
                    try
                    {
                        if (Contiguous(sample, out IntPtr buf) < 0) continue;
                        try
                        {
                            if (Lock(buf, out IntPtr data, out uint blen) < 0) continue;
                            try
                            {
                                int abs = Math.Abs(stride);
                                if (blen < (uint)(abs * h)) continue;
                                // scaled down (nearest) to maxWidth; a negative stride means the rows are stored bottom up
                                int ow = Math.Min(w, maxWidth), oh = Math.Max(1, (int)((long)h * ow / w));
                                var px = new byte[ow * oh * 4];
                                byte* src = (byte*)data;
                                for (int y = 0; y < oh; y++)
                                {
                                    int sy = (int)((long)y * h / oh), row = stride < 0 ? h - 1 - sy : sy;
                                    byte* line = src + (long)row * abs;
                                    for (int x = 0; x < ow; x++)
                                    {
                                        int sx = (int)((long)x * w / ow) * 4, o = (y * ow + x) * 4;
                                        px[o] = line[sx]; px[o + 1] = line[sx + 1]; px[o + 2] = line[sx + 2]; px[o + 3] = 255;
                                    }
                                }
                                return (px, ow, oh);
                            }
                            finally { Unlock(buf); }
                        }
                        finally { Release(buf); }
                    }
                    finally { Release(sample); }
                }
                return null;
            }
            catch { return null; }
            finally { Release(cur); Release(rgb); Release(reader); Release(attrs); MFShutdown(); }
        }
    }
}
