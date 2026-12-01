using System.Runtime.InteropServices;
using OdySee.Convert.Native;

namespace OdySee.Convert
{
    /// <summary>
    /// Plays a video file with the Media Foundation Media Engine (any format Windows can decode, hardware-accelerated,
    /// with audio) in frame-server mode: each new video frame is copied straight into a D3D11 texture of the converter's
    /// device (<see cref="TransferFrame"/>). Raw COM, no packages.
    /// </summary>
    public sealed unsafe class MediaFilePlayer : IDisposable
    {
        // ---- COM plumbing
        private static readonly Guid CLSID_MFMediaEngineClassFactory = new Guid("B44392DA-499B-446b-A4CB-005FEAD0E6D5");
        private static readonly Guid IID_IMFMediaEngineClassFactory = new Guid("4D645ACE-26AA-4688-9BE1-DF3516990B93");
        private static readonly Guid MF_MEDIA_ENGINE_CALLBACK = new Guid("c60381b8-83a4-41f8-a3d0-de05076849a9");
        private static readonly Guid MF_MEDIA_ENGINE_DXGI_MANAGER = new Guid("065702da-1094-486d-8617-ee7cc4ee4648");
        private static readonly Guid MF_MEDIA_ENGINE_VIDEO_OUTPUT_FORMAT = new Guid("5066893c-8cf9-42bc-8b8a-472212e52726");
        private static readonly Guid IID_ID3D10Multithread = new Guid("9B7E4E00-342C-4106-A19F-4F2704F689F0");

        [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
        [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(out IntPtr attrs, uint size);
        [DllImport("mfplat.dll")] private static extern int MFCreateDXGIDeviceManager(out uint token, out IntPtr manager);
        [DllImport("ole32.dll")] private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint ctx, ref Guid iid, out IntPtr obj);
        [DllImport("oleaut32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SysAllocString(string s);
        [DllImport("oleaut32.dll")] private static extern void SysFreeString(IntPtr s);
        [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr r, uint coinit);

        [ComImport, Guid("fee7c112-e776-42b5-9bbf-0048524e2bd5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFMediaEngineNotify { [PreserveSig] int EventNotify(uint evt, UIntPtr param1, uint param2); }

        private sealed class Notify : IMFMediaEngineNotify
        {
            public volatile uint LastEvent; public volatile bool Ended, Error, Loaded;
            public int EventNotify(uint evt, UIntPtr p1, uint p2)
            {
                LastEvent = evt;
                // MF_MEDIA_ENGINE_EVENT: ERROR = 5, LOADEDMETADATA = 10, LOADEDDATA = 11, ENDED = 19
                if (evt == 10 || evt == 11) Loaded = true;
                if (evt == 19) Ended = true;
                if (evt == 5) Error = true;
                return 0;
            }
        }

        private IntPtr _engine, _attrs, _manager, _notifyPtr;
        private Notify _notify;

        public string Path { get; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        private int _storedW;

        /// <summary>
        /// The engine first reports the size stored in the file and, a moment later, the size it shows (a full side-by-side film
        /// marked to show at half width: 3840×804, then 1921×804). Frames handed out keep the shown shape and get black bars in a
        /// target of another shape. Call before handing out a frame: true when the size changed (the target must be made again).
        /// The new size keeps the stored width (no detail lost) with the shown shape: 3840×1608.
        /// </summary>
        public bool RefreshSize()
        {
            uint w, h;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint*, uint*, int>)Fn(_engine, 40))(_engine, &w, &h) < 0 || w == 0 || h == 0) return false;
            int nw = (int)w, nh = (int)h;
            if (nw < _storedW) { nh = (int)Math.Round(nh * (double)_storedW / nw); nw = _storedW; }   // the shown shape at the full stored width
            if (Math.Abs(nw / (double)nh - Width / (double)Height) < 0.01) return false;
            Width = nw; Height = nh;
            return true;
        }
        public int StoredHeight { get; private set; }
        public bool HasAudio { get; private set; }

        private static void* Fn(IntPtr o, int slot) => D3D.Fn(o, slot);

        public MediaFilePlayer(IntPtr d3dDevice, string path)
        {
            Path = path;
            CoInitializeEx(IntPtr.Zero, 0); // MTA (ok if already initialised)
            D3D.Check(MFStartup(0x20070, 0), "MFStartup");
            // the engine shares our D3D11 device: it must be multithread-protected
            if (D3D.QI(d3dDevice, IID_ID3D10Multithread, out var mt) >= 0) { ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Fn(mt, 5))(mt, 1); D3D.Release(mt); }
            D3D.Check(MFCreateDXGIDeviceManager(out uint token, out _manager), "MFCreateDXGIDeviceManager");
            D3D.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int>)Fn(_manager, 7))(_manager, d3dDevice, token), "ResetDevice");

            _notify = new Notify();
            _notifyPtr = Marshal.GetComInterfaceForObject(_notify, typeof(IMFMediaEngineNotify));
            D3D.Check(MFCreateAttributes(out _attrs, 3), "MFCreateAttributes");
            SetUnknown(_attrs, MF_MEDIA_ENGINE_CALLBACK, _notifyPtr);
            SetUnknown(_attrs, MF_MEDIA_ENGINE_DXGI_MANAGER, _manager);
            SetUint32(_attrs, MF_MEDIA_ENGINE_VIDEO_OUTPUT_FORMAT, D3D.DXGI_FORMAT_B8G8R8A8_UNORM);

            Guid clsid = CLSID_MFMediaEngineClassFactory, iid = IID_IMFMediaEngineClassFactory;
            D3D.Check(CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out var factory), "MediaEngine class factory");
            try
            {
                IntPtr eng;
                D3D.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr*, int>)Fn(factory, 3))(factory, 0, _attrs, &eng), "CreateInstance");
                _engine = eng;
            }
            finally { D3D.Release(factory); }

            IntPtr bstr = SysAllocString(path);
            try { D3D.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Fn(_engine, 6))(_engine, bstr), "SetSource"); }
            finally { SysFreeString(bstr); }

            // wait for the metadata (video size) – up to 10 s
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < 10)
            {
                if (_notify.Error) throw new InvalidOperationException("cannot open the video (format not supported?)");
                uint w, h;
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint*, uint*, int>)Fn(_engine, 40))(_engine, &w, &h) >= 0 && w > 0 && h > 0) { Width = (int)w; Height = (int)h; _storedW = Width; break; }
                Thread.Sleep(20);
            }
            if (Width == 0) throw new TimeoutException("video did not load (no video stream?)");
            HasAudio = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Fn(_engine, 39))(_engine) != 0;
        }

        private static void SetUnknown(IntPtr attrs, Guid key, IntPtr value) => D3D.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr, int>)Fn(attrs, 27))(attrs, &key, value), "SetUnknown");
        private static void SetUint32(IntPtr attrs, Guid key, uint value) => D3D.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Fn(attrs, 21))(attrs, &key, value), "SetUINT32");

        // ---- transport (thread-safe in the Media Engine)
        public void Play() => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Fn(_engine, 32))(_engine);
        public void Pause() => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Fn(_engine, 33))(_engine);
        public bool IsPaused => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Fn(_engine, 20))(_engine) != 0;
        public bool IsEnded => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Fn(_engine, 27))(_engine) != 0;
        public double Position => ((delegate* unmanaged[Stdcall]<IntPtr, double>)Fn(_engine, 16))(_engine);
        public double Duration { get { double d = ((delegate* unmanaged[Stdcall]<IntPtr, double>)Fn(_engine, 19))(_engine); return double.IsNaN(d) || double.IsInfinity(d) ? 0 : d; } }
        public void Seek(double seconds) => ((delegate* unmanaged[Stdcall]<IntPtr, double, int>)Fn(_engine, 17))(_engine, Math.Max(0, seconds));
        public double PlaybackRate { get => ((delegate* unmanaged[Stdcall]<IntPtr, double>)Fn(_engine, 23))(_engine); set => ((delegate* unmanaged[Stdcall]<IntPtr, double, int>)Fn(_engine, 24))(_engine, value); }
        public bool Loop { set => ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Fn(_engine, 31))(_engine, value ? 1 : 0); }
        public bool Muted { get => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Fn(_engine, 34))(_engine) != 0; set => ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Fn(_engine, 35))(_engine, value ? 1 : 0); }
        public double Volume { get => ((delegate* unmanaged[Stdcall]<IntPtr, double>)Fn(_engine, 36))(_engine); set => ((delegate* unmanaged[Stdcall]<IntPtr, double, int>)Fn(_engine, 37))(_engine, Math.Clamp(value, 0, 1)); }
        public void TogglePause() { if (IsPaused || IsEnded) Play(); else Pause(); }

        /// <summary>Copies the newest frame into <paramref name="texture"/> (BGRA, render-target bindable). False if there is no new frame.</summary>
        public bool TransferFrame(IntPtr texture, int width, int height) => TransferFrame(texture, width, height, out _);

        /// <summary>As <see cref="TransferFrame(IntPtr,int,int)"/>, with the frame's presentation time in seconds.</summary>
        public bool TransferFrame(IntPtr texture, int width, int height, out double seconds)
        {
            long pts; seconds = 0;
            if (((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Fn(_engine, 44))(_engine, &pts) != 0) return false; // S_FALSE = no new frame
            seconds = pts / 1e7;
            var rect = new D3D.RECT { Right = width, Bottom = height };
            uint border = 0xFF000000; // MFARGB black
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, D3D.RECT*, uint*, int>)Fn(_engine, 43))(_engine, texture, null, &rect, &border);
            return hr >= 0;
        }

        /// <summary>
        /// Diagnostics: one frame of a file the way the 3D player gets it (Media Engine, video device), read back to the CPU as BGRA
        /// at the video's full size. Null when nothing arrives within a few seconds.
        /// </summary>
        public static (byte[] bgra, int w, int h)? GrabFrame(string file, double seconds)
        {
            var (dev, ctx) = D3D.CreateDevice(IntPtr.Zero, 0x800 /*VIDEO_SUPPORT*/);
            IntPtr tex = IntPtr.Zero, stage = IntPtr.Zero;
            try
            {
                using var p = new MediaFilePlayer(dev, file) { Muted = true, Volume = 0 };
                p.Seek(seconds); p.Play();
                var settle = System.Diagnostics.Stopwatch.StartNew();
                while (settle.ElapsedMilliseconds < 500) { p.RefreshSize(); Thread.Sleep(20); }
                int w = p.Width, h = p.Height;
                tex = D3D.CreateTexture2D(dev, new D3D.TEXTURE2D_DESC { Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_RENDER_TARGET | D3D.BIND_SHADER_RESOURCE });
                stage = D3D.CreateTexture2D(dev, new D3D.TEXTURE2D_DESC { Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_STAGING, CPUAccessFlags = D3D.CPU_ACCESS_READ });
                var sw = System.Diagnostics.Stopwatch.StartNew(); bool got = false;
                while (sw.Elapsed.TotalSeconds < 8) { if (p.TransferFrame(tex, w, h, out double pos) && pos >= seconds - 1) { got = true; Thread.Sleep(300); p.TransferFrame(tex, w, h, out _); break; } Thread.Sleep(30); }
                p.Pause();
                if (!got) return null;
                D3D.CopyResource(ctx, stage, tex);
                if (D3D.Map(ctx, stage, 1 /*READ*/, 0, out var m) < 0) return null;
                var px = new byte[w * h * 4];
                for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(m.pData + (int)(y * m.RowPitch), px, y * w * 4, w * 4);
                D3D.Unmap(ctx, stage);
                return (px, w, h);
            }
            finally { D3D.Release(stage); D3D.Release(tex); D3D.Release(ctx); D3D.Release(dev); }
        }

        public void Dispose()
        {
            if (_engine != IntPtr.Zero) { try { ((delegate* unmanaged[Stdcall]<IntPtr, int>)Fn(_engine, 42))(_engine); } catch { } D3D.Release(_engine); _engine = IntPtr.Zero; }
            D3D.Release(_attrs); _attrs = IntPtr.Zero;
            D3D.Release(_manager); _manager = IntPtr.Zero;
            if (_notifyPtr != IntPtr.Zero) { Marshal.Release(_notifyPtr); _notifyPtr = IntPtr.Zero; }
        }
    }
}
