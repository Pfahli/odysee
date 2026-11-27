using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace OdySee.Camera
{
    /// <summary>A video capture device as Media Foundation reports it.</summary>
    public sealed class CameraInfo
    {
        public string Name;
        public string SymbolicLink;   // \\?\usb#vid_04e8&pid_20d7&mi_00#...
        public int Index;
        /// <summary>Not a USB device: the frames the LeiaSR eye tracker publishes in shared memory (3D stays on). See <see cref="SrTrackerCamera"/>.</summary>
        public bool IsSharedTracker;
        /// <summary>The Odyssey 3D eye-tracking stereo camera (docs/re/06 §3.1: vid_04e8 pid_20d7/20d8, interface mi_00).</summary>
        public bool IsOdysseyTracker
        {
            get
            {
                string s = (SymbolicLink ?? "").ToLowerInvariant();
                return (s.Contains("vid_04e8") || s.Contains("vid_4e80")) && (s.Contains("pid_20d7") || s.Contains("pid_20d8"));
            }
        }
        public override string ToString() => IsSharedTracker ? Name : (IsOdysseyTracker ? "[Odyssey tracker] " : "") + Name;
    }

    /// <summary>A running frame source (a UVC camera or the eye tracker's shared frames).</summary>
    public interface ICameraSource : IDisposable
    {
        int Width { get; }
        int Height { get; }
        string NativeFormat { get; }
        /// <summary>Raised on a background thread for every frame.</summary>
        event Action<CameraFrame> FrameArrived;
        event Action<Exception> Failed;
    }

    /// <summary>One converted frame: 32-bit BGRA, top-down rows.</summary>
    public sealed class CameraFrame
    {
        public int Width, Height, Stride;
        public byte[] Bgra;
        public long Timestamp100ns;
    }

    /// <summary>
    /// Minimal Media Foundation capture (MFEnumDeviceSources → SourceReader with video processing → RGB32), using raw COM
    /// vtable calls so no WinRT projection or NuGet package is needed. Works for any UVC camera, including the Odyssey 3D's
    /// stereo eye-tracking camera (1280×480 side-by-side). Only one process can own a camera, so the LeiaSR
    /// "SR Eye Tracker" service must be paused to view the Odyssey camera.
    /// </summary>
    public sealed unsafe class MfCamera : ICameraSource
    {
        // ---------------------------------------------------------------- GUIDs
        private static Guid MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE = new Guid("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
        private static Guid MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID = new Guid("8ac3587a-4ae7-42d8-99e0-0a6013eef90f");
        private static Guid MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME = new Guid("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
        private static Guid MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK = new Guid("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f");
        private static Guid MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING = new Guid("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
        private static Guid MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING = new Guid("0f81da2c-b537-4672-a8b2-a681b17307a3");
        private static Guid MF_MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static Guid MF_MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static Guid MF_MT_FRAME_SIZE = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        private static Guid MF_MT_DEFAULT_STRIDE = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        private static Guid MFMediaType_Video = new Guid("73646976-0000-0010-8000-00aa00389b71");
        private static Guid MFVideoFormat_RGB32 = new Guid("00000016-0000-0010-8000-00aa00389b71");
        private static Guid IID_IMFMediaSource = new Guid("279a808d-aec7-40c8-9c6b-a6b492c78a66");
        private const uint FIRST_VIDEO_STREAM = 0xFFFFFFFC;
        private const uint MF_VERSION = 0x00020070;

        // ---------------------------------------------------------------- native entry points
        [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
        [DllImport("mfplat.dll")] private static extern int MFShutdown();
        [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(out IntPtr attrs, uint initialSize);
        [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr type);
        [DllImport("mf.dll")] private static extern int MFEnumDeviceSources(IntPtr attrs, out IntPtr activates, out uint count);
        [DllImport("mfreadwrite.dll")] private static extern int MFCreateSourceReaderFromMediaSource(IntPtr source, IntPtr attrs, out IntPtr reader);
        [DllImport("ole32.dll")] private static extern void CoTaskMemFree(IntPtr p);

        // ---------------------------------------------------------------- raw vtable helpers (IUnknown 0-2, IMFAttributes 3-32)
        private static void** Vt(IntPtr p) => *(void***)p;
        private static uint Release(IntPtr p) => p == IntPtr.Zero ? 0 : ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Vt(p)[2])(p);
        private static void Check(int hr, string what) { if (hr < 0) throw new COMException(what + " failed (0x" + hr.ToString("X8") + ")", hr); }
        // IMFAttributes
        private static int GetUINT64(IntPtr a, Guid key, out ulong v) { ulong t; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)Vt(a)[8])(a, &key, &t); v = t; return hr; }
        private static int GetUINT32(IntPtr a, Guid key, out uint v) { uint t; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Vt(a)[7])(a, &key, &t); v = t; return hr; }
        private static int GetGUID(IntPtr a, Guid key, out Guid v) { Guid t; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Vt(a)[10])(a, &key, &t); v = t; return hr; }
        private static string GetAllocatedString(IntPtr a, Guid key)
        {
            IntPtr s; uint len;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, uint*, int>)Vt(a)[13])(a, &key, &s, &len);
            if (hr < 0) return null;
            string r = Marshal.PtrToStringUni(s, (int)len); CoTaskMemFree(s); return r;
        }
        private static int SetUINT32(IntPtr a, Guid key, uint v) => ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Vt(a)[21])(a, &key, v);
        private static int SetUINT64(IntPtr a, Guid key, ulong v) => ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)Vt(a)[22])(a, &key, v);
        private static int SetGUID(IntPtr a, Guid key, Guid v) => ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Vt(a)[24])(a, &key, &v);
        // IMFActivate::ActivateObject (33)
        private static int ActivateObject(IntPtr act, Guid iid, out IntPtr obj) { IntPtr o; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Vt(act)[33])(act, &iid, &o); obj = o; return hr; }
        private static int ShutdownObject(IntPtr act) => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Vt(act)[34])(act);
        // IMFSourceReader (IUnknown + 3..12)
        private static int SetStreamSelection(IntPtr r, uint stream, bool sel) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)Vt(r)[4])(r, stream, sel ? 1 : 0);
        private static int GetNativeMediaType(IntPtr r, uint stream, uint index, out IntPtr type) { IntPtr t; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)Vt(r)[5])(r, stream, index, &t); type = t; return hr; }
        private static int GetCurrentMediaType(IntPtr r, uint stream, out IntPtr type) { IntPtr t; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vt(r)[6])(r, stream, &t); type = t; return hr; }
        private static int SetCurrentMediaType(IntPtr r, uint stream, IntPtr type) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Vt(r)[7])(r, stream, IntPtr.Zero, type);
        private static int ReadSample(IntPtr r, uint stream, out uint flags, out long ts, out IntPtr sample)
        {
            uint actual, f; long t; IntPtr s;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Vt(r)[9])(r, stream, 0, &actual, &f, &t, &s);
            flags = f; ts = t; sample = s; return hr;
        }
        // IMFSample::ConvertToContiguousBuffer (41)
        private static int ConvertToContiguousBuffer(IntPtr s, out IntPtr buf) { IntPtr b; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vt(s)[41])(s, &b); buf = b; return hr; }
        // IMFMediaBuffer Lock(3)/Unlock(4)
        private static int Lock(IntPtr b, out IntPtr data, out uint max, out uint cur) { IntPtr d; uint m, c; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, uint*, uint*, int>)Vt(b)[3])(b, &d, &m, &c); data = d; max = m; cur = c; return hr; }
        private static int Unlock(IntPtr b) => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Vt(b)[4])(b);

        private static int _startups;
        private static void Startup() { if (Interlocked.Increment(ref _startups) == 1) Check(MFStartup(MF_VERSION, 0), "MFStartup"); }
        private static void Shutdown() { if (Interlocked.Decrement(ref _startups) == 0) MFShutdown(); }

        // ---------------------------------------------------------------- enumeration
        private static IntPtr[] EnumActivates()
        {
            Check(MFCreateAttributes(out var attrs, 1), "MFCreateAttributes");
            try
            {
                Check(SetGUID(attrs, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID), "SetGUID");
                Check(MFEnumDeviceSources(attrs, out var arr, out uint n), "MFEnumDeviceSources");
                var list = new IntPtr[n];
                for (int i = 0; i < n; i++) list[i] = Marshal.ReadIntPtr(arr, i * IntPtr.Size);
                CoTaskMemFree(arr);
                return list;
            }
            finally { Release(attrs); }
        }

        public static List<CameraInfo> Enumerate()
        {
            var result = new List<CameraInfo>();
            Startup();
            try
            {
                var acts = EnumActivates();
                for (int i = 0; i < acts.Length; i++)
                {
                    result.Add(new CameraInfo
                    {
                        Index = i,
                        Name = GetAllocatedString(acts[i], MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME) ?? "camera " + i,
                        SymbolicLink = GetAllocatedString(acts[i], MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK),
                    });
                    Release(acts[i]);
                }
            }
            finally { Shutdown(); }
            return result;
        }

        // ---------------------------------------------------------------- capture
        private IntPtr _activate, _source, _reader;
        private Thread _thread;
        private volatile bool _stop;
        public CameraInfo Device { get; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        public string NativeFormat { get; private set; }
        /// <summary>Raised on the capture thread for every frame.</summary>
        public event Action<CameraFrame> FrameArrived;
        public event Action<Exception> Failed;

        private MfCamera(CameraInfo dev) { Device = dev; }

        /// <summary>Opens the camera (by symbolic link) and starts capturing on a background thread.</summary>
        public static MfCamera Open(CameraInfo dev)
        {
            Startup();
            var cam = new MfCamera(dev);
            try { cam.Init(); }
            catch { cam.Dispose(); throw; }
            return cam;
        }

        private void Init()
        {
            var acts = EnumActivates();
            for (int i = 0; i < acts.Length; i++)
            {
                if (_activate == IntPtr.Zero && string.Equals(GetAllocatedString(acts[i], MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK), Device.SymbolicLink, StringComparison.OrdinalIgnoreCase))
                    _activate = acts[i];
                else Release(acts[i]);
            }
            if (_activate == IntPtr.Zero) throw new InvalidOperationException("Camera not found (unplugged?): " + Device.Name);
            Check(ActivateObject(_activate, IID_IMFMediaSource, out _source), "ActivateObject (camera busy? the SR Eye Tracker may be using it)");

            Check(MFCreateAttributes(out var ra, 1), "MFCreateAttributes");
            try
            {
                // let MF decode MJPG/YUY2 → RGB32 (advanced processor = full colour conversion; the legacy flag produced empty frames)
                SetUINT32(ra, MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING, 1);
                Check(MFCreateSourceReaderFromMediaSource(_source, ra, out _reader), "MFCreateSourceReaderFromMediaSource");
            }
            finally { Release(ra); }
            SetStreamSelection(_reader, FIRST_VIDEO_STREAM, true);

            // pick the largest native mode (the Odyssey camera's full 1280×480 side-by-side frame)
            IntPtr best = IntPtr.Zero; ulong bestArea = 0; ulong bestSize = 0;
            for (uint i = 0; GetNativeMediaType(_reader, FIRST_VIDEO_STREAM, i, out var t) >= 0; i++)
            {
                if (GetUINT64(t, MF_MT_FRAME_SIZE, out var fs) >= 0)
                {
                    ulong area = (fs >> 32) * (fs & 0xFFFFFFFF);
                    if (area > bestArea) { Release(best); best = t; bestArea = area; bestSize = fs; continue; }
                }
                Release(t);
            }
            if (best != IntPtr.Zero)
            {
                if (GetGUID(best, MF_MT_SUBTYPE, out var sub) >= 0) NativeFormat = FourCC(sub);
                SetCurrentMediaType(_reader, FIRST_VIDEO_STREAM, best);
                Release(best);
            }

            Check(MFCreateMediaType(out var rgb), "MFCreateMediaType");
            try
            {
                SetGUID(rgb, MF_MT_MAJOR_TYPE, MFMediaType_Video);
                SetGUID(rgb, MF_MT_SUBTYPE, MFVideoFormat_RGB32);
                if (bestSize != 0) SetUINT64(rgb, MF_MT_FRAME_SIZE, bestSize);
                Check(SetCurrentMediaType(_reader, FIRST_VIDEO_STREAM, rgb), "SetCurrentMediaType(RGB32)");
            }
            finally { Release(rgb); }

            Check(GetCurrentMediaType(_reader, FIRST_VIDEO_STREAM, out var cur), "GetCurrentMediaType");
            try
            {
                if (GetUINT64(cur, MF_MT_FRAME_SIZE, out var fs) >= 0) { Width = (int)(fs >> 32); Height = (int)(fs & 0xFFFFFFFF); }
                _defaultStride = GetUINT32(cur, MF_MT_DEFAULT_STRIDE, out var st) >= 0 ? unchecked((int)st) : Width * 4;
            }
            finally { Release(cur); }

            _thread = new Thread(CaptureLoop) { IsBackground = true, Name = "OdySee.Camera" };
            _thread.Start();
        }

        private int _defaultStride;

        /// <summary>Diagnostics: reads one sample in the camera's native format (no conversion) and returns format + leading bytes.</summary>
        public static string ProbeNative(CameraInfo dev, int bytes = 32)
        {
            Startup();
            var cam = new MfCamera(dev);
            try
            {
                var acts = EnumActivates();
                foreach (var a in acts)
                {
                    if (cam._activate == IntPtr.Zero && string.Equals(GetAllocatedString(a, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK), dev.SymbolicLink, StringComparison.OrdinalIgnoreCase)) cam._activate = a;
                    else Release(a);
                }
                if (cam._activate == IntPtr.Zero) return "not found";
                Check(ActivateObject(cam._activate, IID_IMFMediaSource, out cam._source), "ActivateObject");
                Check(MFCreateSourceReaderFromMediaSource(cam._source, IntPtr.Zero, out cam._reader), "SourceReader");
                SetStreamSelection(cam._reader, FIRST_VIDEO_STREAM, true);
                string fmt = "?";
                if (GetCurrentMediaType(cam._reader, FIRST_VIDEO_STREAM, out var t) >= 0)
                {
                    if (GetGUID(t, MF_MT_SUBTYPE, out var sub) >= 0) fmt = FourCC(sub);
                    if (GetUINT64(t, MF_MT_FRAME_SIZE, out var fs) >= 0) fmt += " " + (fs >> 32) + "x" + (fs & 0xFFFFFFFF);
                    Release(t);
                }
                for (int tries = 0; tries < 30; tries++)
                {
                    Check(ReadSample(cam._reader, FIRST_VIDEO_STREAM, out _, out _, out var s), "ReadSample");
                    if (s == IntPtr.Zero) continue;
                    try
                    {
                        if (tries < 5) continue; // let exposure settle
                        Check(ConvertToContiguousBuffer(s, out var buf), "Buffer");
                        try
                        {
                            Check(Lock(buf, out var data, out _, out uint len), "Lock");
                            try
                            {
                                var b = new byte[Math.Min(bytes, (int)len)]; Marshal.Copy(data + (int)(len / 2), b, 0, b.Length); // middle of the frame
                                return fmt + "  len=" + len + "  mid-frame bytes: " + BitConverter.ToString(b);
                            }
                            finally { Unlock(buf); }
                        }
                        finally { Release(buf); }
                    }
                    finally { Release(s); }
                }
                return fmt + "  no sample";
            }
            finally { cam.Dispose(); }
        }

        private static string FourCC(Guid g)
        {
            var b = g.ToByteArray();
            bool printable = true; for (int i = 0; i < 4; i++) if (b[i] < 32 || b[i] > 126) printable = false;
            return printable ? System.Text.Encoding.ASCII.GetString(b, 0, 4) : g.ToString();
        }

        private void CaptureLoop()
        {
            try
            {
                while (!_stop)
                {
                    int hr = ReadSample(_reader, FIRST_VIDEO_STREAM, out uint flags, out long ts, out IntPtr sample);
                    if (hr < 0) throw new COMException("ReadSample failed (0x" + hr.ToString("X8") + ")", hr);
                    if ((flags & 0x2) != 0) break;          // MF_SOURCE_READERF_ENDOFSTREAM
                    if (sample == IntPtr.Zero) continue;    // stream tick / gap
                    try
                    {
                        if (ConvertToContiguousBuffer(sample, out var buf) < 0) continue;
                        try
                        {
                            if (Lock(buf, out var data, out _, out uint len) < 0) continue;
                            try
                            {
                                int w = Width, h = Height, rowBytes = w * 4;
                                if (w <= 0 || h <= 0 || len < (uint)(rowBytes * h)) continue;
                                var frame = new CameraFrame { Width = w, Height = h, Stride = rowBytes, Bgra = new byte[rowBytes * h], Timestamp100ns = ts };
                                int stride = _defaultStride == 0 ? rowBytes : _defaultStride;
                                for (int y = 0; y < h; y++)
                                {
                                    // negative default stride = bottom-up RGB → flip
                                    int srcRow = stride < 0 ? (h - 1 - y) : y;
                                    Marshal.Copy(data + srcRow * Math.Abs(stride), frame.Bgra, y * rowBytes, rowBytes);
                                }
                                for (int i = 3; i < frame.Bgra.Length; i += 4) frame.Bgra[i] = 255; // RGB32 has undefined alpha
                                FrameArrived?.Invoke(frame);
                            }
                            finally { Unlock(buf); }
                        }
                        finally { Release(buf); }
                    }
                    finally { Release(sample); }
                }
            }
            catch (Exception ex) { if (!_stop) Failed?.Invoke(ex); }
        }

        public void Dispose()
        {
            _stop = true;
            try { _thread?.Join(1500); } catch { }
            Release(_reader); _reader = IntPtr.Zero;
            if (_activate != IntPtr.Zero) { try { ShutdownObject(_activate); } catch { } }
            Release(_source); _source = IntPtr.Zero;
            Release(_activate); _activate = IntPtr.Zero;
            Shutdown();
        }
    }
}
