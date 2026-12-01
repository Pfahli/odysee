using System.Diagnostics;
using System.Runtime.InteropServices;
using OdySee.Convert.Native;

namespace OdySee.Convert
{
    public enum StereoOutput { SideBySide = 0, Anaglyph = 1, DepthView = 2 }

    /// <summary>Live-tunable settings (read every frame).</summary>
    /// <summary>
    /// Off = head-locked picture (normal). Anchored = the screen stays fixed in the room (turn your head to look around it).
    /// Follow = anchored, but the screen slowly re-centres in front of you (like a gimbal).
    /// </summary>
    public enum VirtualScreenMode { Off, Anchored, Follow }

    public sealed class StereoSettings
    {
        /// <summary>Maximum disparity per eye as a fraction of the eye image width (0.025 ≈ 48 px at 1920).</summary>
        public float Strength { get; set; } = 0.025f;
        /// <summary>Depth (0 far … 1 near) that lands on the screen plane; nearer pops out.</summary>
        public float Convergence { get; set; } = 0.35f;
        public bool SwapEyes { get; set; }
        public StereoOutput Output { get; set; } = StereoOutput.SideBySide;
        public bool DrawCursor { get; set; } = true;
        /// <summary>Keep the edges of foreground objects (windows) intact at depth jumps; the background stretches instead.</summary>
        public bool EdgeProtect { get; set; } = true;
        /// <summary>Softens the depth map over this many model texels before warping (0 = off): fewer torn edges with sharp models.</summary>
        public float DepthSmoothing { get; set; } = 3f;
        /// <summary>Wait for vblank (true) or present as fast as possible (false).</summary>
        public bool VSync { get; set; } = true;
        /// <summary>Optional head-tracked look-around (motion parallax): the converted picture changes with head position.</summary>
        public bool HeadTracking { get; set; }
        /// <summary>Head source used when <see cref="HeadTracking"/> is on (LeiaSR eye tracker, simulator …).</summary>
        public IHeadSource HeadSource { get; set; }
        /// <summary>Look-around strength: parallax at full head offset, as a fraction of the image width per unit depth.</summary>
        public float LookAround { get; set; } = 0.03f;
        public bool LookAroundVertical { get; set; } = true;
        public HeadFilter HeadFilter { get; } = new HeadFilter();

        // ---- glasses: virtual screen from head orientation (3DoF) and position (6DoF)
        /// <summary>Head pose for the virtual screen (glasses IMU, OpenTrack, simulator); null = none.</summary>
        public OdySee.Glasses.IHeadPoseSource HeadPoseSource { get; set; }
        public VirtualScreenMode VirtualScreen { get; set; } = VirtualScreenMode.Off;
        /// <summary>Distance of the virtual screen in metres.</summary>
        public float ScreenDistance { get; set; } = 2.0f;
        /// <summary>Width of the virtual screen in metres (height follows the source aspect ratio).</summary>
        public float ScreenWidth { get; set; } = 1.4f;
        /// <summary>Diagonal field of view of the glasses per eye, degrees.</summary>
        public float GlassesFov { get; set; } = 46f;
        public float IpdMm { get; set; } = 63f;
        /// <summary>Follow mode: seconds for the screen to catch up with the head.</summary>
        public float FollowSeconds { get; set; } = 1.5f;
    }

    /// <summary>How the source picture is laid out: a normal 2D picture (converted with the depth model) or already stereo.</summary>
    public enum StereoInput { Mono2D = 0, SideBySide = 1, TopBottom = 2 }

    public sealed class ConverterOptions
    {
        /// <summary>Play this video file instead of capturing a monitor (3D player).</summary>
        public string MediaFile;
        public StereoInput Input = StereoInput.Mono2D;
        public bool LoopMedia;
        /// <summary>Keep the content's aspect ratio (black bars) instead of stretching it to the output.</summary>
        public bool Letterbox = true;
        public DepthModelInfo Model;
        /// <summary>Model input height for dynamic models (width follows the source aspect ratio, multiples of 14).</summary>
        public int DynamicHeight = 294;
        public DepthBackend Backend = DepthBackend.DirectML;
        /// <summary>Source monitor (DXGI device name like \\.\DISPLAY1); null = primary.</summary>
        public string SourceMonitor;
        /// <summary>Output monitor for a borderless full-screen window; null = a normal resizable preview window.</summary>
        public string OutputMonitor;
        /// <summary>Let clicks pass through the full-screen output window to the app below.</summary>
        public bool ClickThrough = true;
        /// <summary>Weave with the LeiaSR DX11 weaver (glasses-free 3D on SR displays such as the Odyssey 3D), in a window or full screen.</summary>
        public bool SrWeave;
        /// <summary>Player: find out from the picture whether the video is side by side, top / bottom or 2D (then the depth AI runs).</summary>
        public bool AutoDetect;
        /// <summary>Player: display name (web videos: the page title), used for the window title.</summary>
        public string Title;
        /// <summary>Player: the monitor the window opens on (the Odyssey 3D); null = primary.</summary>
        public string WindowMonitor;
        /// <summary>Player: depth models the viewer can switch between (AI panel); the first available one is used when Model is null.</summary>
        public List<DepthModelInfo> Models;
        /// <summary>Player: read-ahead in seconds (0 = off). A second, silent decoder runs this far ahead and the depth AI works on its
        /// frames, so every shown frame gets the depth map computed for it instead of a late one.</summary>
        public double DepthBuffer;
        /// <summary>Player: start position in seconds (links with ?t=…).</summary>
        public double StartSeconds;
        /// <summary>Player: subtitle file (.srt / .vtt) shown from the start.</summary>
        public string SubtitleFile;
        /// <summary>Player: open full screen on the window's monitor.</summary>
        public bool StartFullScreen;
    }

    public sealed class ConverterStats
    {
        public double CaptureFps, DepthFps, DepthMs, OutputFps;
        public int ModelWidth, ModelHeight, SourceWidth, SourceHeight;
        public string Backend, Adapter;
        /// <summary>"LeiaSR weaver" when weaving, the reason when it could not start, or null.</summary>
        public string Weaver;
        public int LastAcquireHr, Timeouts, Loops;
        public float HeadX, HeadY; public bool HeadActive;
        public string Pose = "";
        /// <summary>Player read-ahead: which frame's depth the shown frame uses.</summary>
        public string DepthInfo = "";
        public override string ToString() =>
            $"capture {CaptureFps:0} fps · depth {DepthFps:0} fps ({DepthMs:0.0} ms, {ModelWidth}×{ModelHeight}, {Backend}) · output {OutputFps:0} fps";
    }

    /// <summary>
    /// Real-time 2D → 3D: DXGI Desktop Duplication → GPU downscale to the model size → depth (worker thread, own rate)
    /// → per-pixel stereo synthesis in a pixel shader from the full-resolution desktop texture → swap chain.
    /// Only the small model image (~0.6 MB) goes to the CPU and the depth map comes back; the desktop never leaves the GPU.
    /// The output window is excluded from capture (WDA_EXCLUDEFROMCAPTURE), so it can cover the source monitor.
    /// </summary>
    public sealed unsafe partial class StereoConverter : IDisposable
    {
        public StereoSettings Settings { get; } = new StereoSettings();
        public ConverterStats Stats { get; } = new ConverterStats();
        public event Action<Exception> Failed;
        public event Action Stopped;
        /// <summary>The output window exists (render thread). Used to hand it to an external weaver.</summary>
        public event Action<IntPtr> WindowCreated;
        public bool Running => _thread != null && _thread.IsAlive;

        private readonly ConverterOptions _opt;
        private Thread _thread, _depthThread;
        private volatile bool _stop;

        // depth worker hand-off
        private readonly object _lock = new object();
        private byte[] _rgba; private float[] _depthWork, _depthReady; private bool _inputReady, _depthNew, _workerBusy;
        private volatile bool _depthStop;
        private double _inputPts = -1, _readyPts = -1;   // frame time of the model input / of the newest depth map (read-ahead)
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private DepthEngine _engine;

        public StereoConverter(ConverterOptions opt) { _opt = opt; _input = opt.Input; }

        public void Start()
        {
            if (Running) return;
            _stop = false;
            _thread = new Thread(RenderThread) { IsBackground = true, Name = "OdySee 2D→3D render", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        public void Stop()
        {
            _stop = true; _wake.Set();
            _thread?.Join(3000);
        }

        public void Dispose() => Stop();

        // ================================================================ depth worker
        private void DepthThread()
        {
            var sw = Stopwatch.StartNew(); int n = 0; double ms = 0;
            while (!_stop && !_depthStop)
            {
                _wake.WaitOne(100);
                byte[] input = null; double pts = -1;
                lock (_lock) { if (_inputReady) { input = _rgba; pts = _inputPts; _inputReady = false; _workerBusy = true; } }
                if (input == null) continue;
                try
                {
                    _engine.Run(input, _engine.Width * 4, _depthWork);
                    lock (_lock) { var t = _depthReady; _depthReady = _depthWork; _depthWork = t; _depthNew = true; _workerBusy = false; _readyPts = pts; }
                    n++; ms += _engine.LastMs;
                    if (sw.Elapsed.TotalSeconds >= 1) { Stats.DepthFps = n / sw.Elapsed.TotalSeconds; Stats.DepthMs = ms / Math.Max(1, n); n = 0; ms = 0; sw.Restart(); }
                }
                catch (Exception ex) { lock (_lock) _workerBusy = false; Failed?.Invoke(ex); _stop = true; }
            }
        }

        // ================================================================ render thread
        private IntPtr _factory, _adapter, _output1, _dev, _ctx, _dup, _swap, _hwnd;
        private IntPtr _desk, _deskSrv, _small, _smallRtv, _smallSrv, _depthTex, _depthSrv, _cb, _vs, _psDown, _psStereo, _sampler, _back, _backRtv;
        private IntPtr[] _staging = new IntPtr[2];
        private MediaFilePlayer _player;
        /// <summary>The media player when playing a file (transport: play, pause, seek, volume); null for screen capture.</summary>
        public MediaFilePlayer Player => _player;
        private int MW => _engine?.Width ?? 16;
        private int MH => _engine?.Height ?? 16;
        private float _eyeAspect = 16f / 9; // display aspect of one eye's content
        private D3D.RECT _srcRect;
        private uint _outW, _outH;

        private void RenderThread()
        {
            try
            {
                SetThreadDpiAwarenessContext((IntPtr)(-4)); // per-monitor v2: real pixel coordinates for the window, cursor and outputs
                InitDevice();
                InitWindow();
                InitPipeline();
                if (_engine != null) StartDepthThread();
                Loop();
            }
            catch (Exception ex) { if (!_stop) Failed?.Invoke(ex); }
            finally
            {
                _stop = true; _wake.Set();
                _depthThread?.Join(2000);
                Cleanup();
                Stopped?.Invoke();
            }
        }

        private void StartDepthThread()
        {
            _depthThread = new Thread(DepthThread) { IsBackground = true, Name = "OdySee 2D→3D depth", Priority = ThreadPriority.AboveNormal };
            _depthThread.Start();
        }

        private void InitDevice()
        {
            _factory = D3D.CreateFactory();
            if (_opt.MediaFile != null) { InitMediaSource(); return; }
            // find the adapter + output of the source monitor
            for (uint a = 0; _output1 == IntPtr.Zero && D3D.EnumAdapters1(_factory, a, out var adapter) >= 0; a++)
            {
                for (uint o = 0; D3D.EnumOutputs(adapter, o, out var output) >= 0; o++)
                {
                    var d = D3D.OutputDesc(output);
                    bool match = _opt.SourceMonitor == null ? (d.Desktop.Left == 0 && d.Desktop.Top == 0) : string.Equals(d.DeviceName, _opt.SourceMonitor, StringComparison.OrdinalIgnoreCase);
                    if (match && d.Attached != 0)
                    {
                        D3D.Check(D3D.QI(output, D3D.IID_IDXGIOutput1, out _output1), "IDXGIOutput1");
                        _adapter = adapter; _srcRect = d.Desktop;
                        D3D.Release(output);
                        break;
                    }
                    D3D.Release(output);
                }
                if (_output1 == IntPtr.Zero) D3D.Release(adapter);
            }
            if (_output1 == IntPtr.Zero) throw new InvalidOperationException("source monitor not found: " + (_opt.SourceMonitor ?? "primary"));
            Stats.Adapter = D3D.AdapterName(_adapter);
            (_dev, _ctx) = D3D.CreateDevice(_adapter);
            _dup = D3D.DuplicateOutput(_output1, _dev);
            Stats.SourceWidth = _srcRect.Right - _srcRect.Left; Stats.SourceHeight = _srcRect.Bottom - _srcRect.Top;
            _eyeAspect = EyeAspectFor(_input);
            if (_input == StereoInput.Mono2D) InitDepthEngine();
            else Stats.Backend = "stereo input (no depth model)";   // e.g. a game showing Geo-11's side-by-side picture: weave it as it is
        }

        /// <summary>3D player: decode a video file into the source texture (Media Engine, hardware decoding, audio).</summary>
        private void InitMediaSource()
        {
            D3D.Check(D3D.EnumAdapters1(_factory, 0, out _adapter), "EnumAdapters1");
            Stats.Adapter = D3D.AdapterName(_adapter);
            (_dev, _ctx) = D3D.CreateDevice(_adapter, 0x800 /*VIDEO_SUPPORT*/);
            _player = new MediaFilePlayer(_dev, _opt.MediaFile);
            _player.Loop = _opt.LoopMedia;
            Stats.SourceWidth = _player.Width; Stats.SourceHeight = _player.Height;
            _desk = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = (uint)_player.Width, Height = (uint)_player.Height, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_RENDER_TARGET | D3D.BIND_SHADER_RESOURCE });
            _deskSrv = D3D.CreateSRV(_dev, _desk);
            _eyeAspect = EyeAspectFor(_input);
            if (_opt.AutoDetect) { _detecting = true; Stats.Backend = "detecting the 3D format"; }
            else if (_input == StereoInput.Mono2D) InitDepthEngine();
            else { Stats.Backend = "stereo input (no depth model)"; }
            if (_opt.StartSeconds > 0) _player.Seek(_opt.StartSeconds);
            _player.Play();
        }

        /// <summary>The video's shown size changed (see <see cref="MediaFilePlayer.RefreshSize"/>): the frame textures are made again.</summary>
        private void PlayerSizeChanged()
        {
            Stats.SourceWidth = _player.Width; Stats.SourceHeight = _player.Height;
            D3D.Release(_deskSrv); D3D.Release(_desk);
            _desk = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = (uint)_player.Width, Height = (uint)_player.Height, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_RENDER_TARGET | D3D.BIND_SHADER_RESOURCE });
            _deskSrv = D3D.CreateSRV(_dev, _desk);
            DropAheadTexture();   // the read-ahead copy has the old size: made again on its next frame
            _eyeAspect = EyeAspectFor(_input);
        }

        /// <summary>Display aspect of one eye: full SBS (e.g. 3840x1080) carries two 16:9 eyes; half SBS (1920x1080) is stretched back to 16:9.</summary>
        private float EyeAspectFor(StereoInput input)
        {
            float a = (float)Stats.SourceWidth / Math.Max(1, Stats.SourceHeight);
            return input == StereoInput.SideBySide ? (a >= 3f ? a / 2 : a) : input == StereoInput.TopBottom ? (a <= 1.2f ? a * 2 : a) : a;
        }

        private void InitDepthEngine() => UseEngine(NewEngine());

        private DepthEngine NewEngine()
        {
            _opt.Model ??= _opt.Models?.FirstOrDefault(m => m.Available);
            if (_opt.Model == null) throw new InvalidOperationException("no depth model selected");
            // depth engine: dynamic models follow the source aspect ratio (multiples of 14 for ViT patching)
            int mh = _opt.DynamicHeight, mw = (int)Math.Round(mh * (double)Stats.SourceWidth / Math.Max(1, Stats.SourceHeight) / 14.0) * 14;
            return new DepthEngine(_opt.Model, Math.Max(14, mw), mh, _opt.Backend);
        }

        private void UseEngine(DepthEngine e)
        {
            _engine = e;
            Stats.ModelWidth = _engine.Width; Stats.ModelHeight = _engine.Height; Stats.Backend = _engine.Backend.ToString();
            _rgba = new byte[_engine.Width * _engine.Height * 4];
            _depthWork = new float[_engine.Width * _engine.Height];
            _depthReady = new float[_engine.Width * _engine.Height];
        }

        /// <summary>Picks an input layout from the file name (_SBS, HSBS, 3D-SBS, _TB, OU, ...) and the frame shape.</summary>
        public static StereoInput GuessInput(string file, int width = 0, int height = 0)
        {
            string n = System.IO.Path.GetFileNameWithoutExtension(file ?? "").ToUpperInvariant();
            string[] sbs = { "SBS", "HSBS", "FSBS", "LR", "3D-SBS", "HALF-SBS", "FULL-SBS" };
            string[] tb = { "TB", "HTB", "FTB", "OU", "HOU", "TAB", "3D-TB" };
            var tokens = System.Text.RegularExpressions.Regex.Split(n, "[^A-Z0-9-]+").Where(t => t.Length > 0).ToList();
            if (tokens.Any(t => sbs.Contains(t)) || n.Contains("SIDE-BY-SIDE") || n.Contains("SIDEBYSIDE") || n.Contains("HSBS")) return StereoInput.SideBySide;
            if (tokens.Any(t => tb.Contains(t)) || n.Contains("TOP-BOTTOM") || n.Contains("TOPBOTTOM") || n.Contains("OVER-UNDER")) return StereoInput.TopBottom;
            if (width > 0 && height > 0 && (double)width / height >= 3.2) return StereoInput.SideBySide; // 32:9 is full SBS
            return StereoInput.Mono2D;
        }

        // ---------------------------------------------------------------- window
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX { public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra; public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string lpszMenuName, lpszClassName; public IntPtr hIconSm; }
        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEX c);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool PeekMessageW(out MSG m, IntPtr h, uint min, uint max, uint remove);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG m);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG m);
        [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out D3D.RECT r);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
        [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr inst, IntPtr id);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string n);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr m, string n);
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        private static ushort _cls;

        private void InitWindow()
        {
            if (_player != null) CreatePlayerWindow();
            else CreateConverterWindow();
            // WDA_EXCLUDEFROMCAPTURE: the desktop converter must never capture its own output. The file player captures nothing,
            // so its window stays capturable (Samsung's Odyssey3DPlayer weaves a window by capturing it).
            if (_player == null) SetWindowDisplayAffinity(_hwnd, 0x11);
            try { WindowCreated?.Invoke(_hwnd); } catch { }
            GetClientRect(_hwnd, out var cr);
            _outW = (uint)Math.Max(1, cr.Right - cr.Left); _outH = (uint)Math.Max(1, cr.Bottom - cr.Top);

            D3D.Check(D3D.QI(_factory, D3D.IID_IDXGIFactory2, out var f2), "IDXGIFactory2");
            var sd = new D3D.SWAP_CHAIN_DESC1 { Width = _outW, Height = _outH, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, BufferUsage = 0x20, BufferCount = 2, SwapEffect = 4 /*FLIP_DISCARD*/ };
            try { _swap = D3D.CreateSwapChainForHwnd(f2, _dev, _hwnd, sd); }
            catch { sd.SwapEffect = 0; sd.BufferCount = 1; _swap = D3D.CreateSwapChainForHwnd(f2, _dev, _hwnd, sd); } // layered windows may need the blt model
            D3D.Release(f2);
            _back = D3D.GetBuffer(_swap); _backRtv = D3D.CreateRTV(_dev, _back);
            if (_opt.SrWeave) InitSrWeaver();
            if (_weaver != null && _player == null && _opt.OutputMonitor != null && Settings.DrawCursor) { Native.SystemCursor.Hide(); _hidCursor = true; }
        }

        /// <summary>Desktop 2D to 3D: a click-through full-screen window on the output monitor, or a preview window.</summary>
        private void CreateConverterWindow()
        {
            if (_cls == 0)
            {
                var wc = new WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = GetProcAddress(GetModuleHandleW("user32.dll"), "DefWindowProcW"),
                    hInstance = GetModuleHandleW(null), hCursor = LoadCursorW(IntPtr.Zero, (IntPtr)32512), lpszClassName = "OdySee2Dto3D",
                };
                _cls = RegisterClassExW(ref wc);
            }
            int x, y, w, h; uint style, ex;
            D3D.RECT r = default;
            bool full = _opt.OutputMonitor != null && FindMonitorRect(_opt.OutputMonitor, out r);
            if (full)
            {
                x = r.Left; y = r.Top; w = r.Right - r.Left; h = r.Bottom - r.Top;
                style = 0x80000000 | 0x10000000; // WS_POPUP | WS_VISIBLE
                ex = 0x8 | 0x80 | 0x08000000;     // TOPMOST | TOOLWINDOW | NOACTIVATE
                if (_opt.ClickThrough && _player == null) ex |= 0x80000 | 0x20; // LAYERED | TRANSPARENT
                if (_player != null) ex = 0x8;                                 // player: topmost, focusable (keyboard)
            }
            else
            {
                w = Math.Max(640, Stats.SourceWidth / 2); h = Math.Max(360, Stats.SourceHeight / 2);
                x = _srcRect.Left + 40; y = _srcRect.Top + 40;
                if (_player != null) { w = 1280; h = (int)(1280 / Math.Max(0.5f, _eyeAspect)) + 40; x = 120; y = 120; }
                style = 0x00CF0000 | 0x10000000; ex = 0; // WS_OVERLAPPEDWINDOW | WS_VISIBLE
            }
            _hwnd = CreateWindowExW(ex, "OdySee2Dto3D", _player != null ? "OdySee 3D Player · " + System.IO.Path.GetFileName(_opt.MediaFile) + "   (Space pause · ←/→ seek · ↑/↓ volume · M mute · Esc close)" : "OdySee 2D → 3D", style, x, y, w, h, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx failed: " + Marshal.GetLastWin32Error());
            if (full && _opt.ClickThrough) SetLayeredWindowAttributes(_hwnd, 0, 255, 2 /*LWA_ALPHA*/);
        }

        // LeiaSR weaving: the stereo pass renders side by side into _sbs, the weaver weaves it into the back buffer
        private Native.SrWeaver _weaver;
        private bool _hidCursor;
        private IntPtr _sbs, _sbsRtv, _sbsSrv;

        private void InitSrWeaver()
        {
            _weaver = Native.SrWeaver.Create(_ctx, _hwnd, 5.0, out var err);
            if (_weaver == null) { Stats.Weaver = "not weaving: " + err; return; }
            CreateSbs();
            Settings.Output = StereoOutput.SideBySide; // the weaver takes side by side
            Stats.Weaver = "LeiaSR weaver";
            _woven = true;
        }

        /// <summary>The side-by-side texture the weaver reads (window size), handed to the weaver.</summary>
        private void CreateSbs()
        {
            foreach (var p in new[] { _sbsSrv, _sbsRtv, _sbs }) D3D.Release(p);
            _sbs = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = _outW, Height = _outH, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_RENDER_TARGET | D3D.BIND_SHADER_RESOURCE });
            _sbsRtv = D3D.CreateRTV(_dev, _sbs); _sbsSrv = D3D.CreateSRV(_dev, _sbs);
            _weaver.SetInput(_sbsSrv, (int)_outW / 2, (int)_outH, (int)D3D.DXGI_FORMAT_B8G8R8A8_UNORM);
        }

        private bool FindMonitorRect(string name, out D3D.RECT r)
        {
            r = default;
            for (uint a = 0; D3D.EnumAdapters1(_factory, a, out var adapter) >= 0; a++)
            {
                for (uint o = 0; D3D.EnumOutputs(adapter, o, out var output) >= 0; o++)
                {
                    var d = D3D.OutputDesc(output); D3D.Release(output);
                    if (string.Equals(d.DeviceName, name, StringComparison.OrdinalIgnoreCase)) { r = d.Desktop; D3D.Release(adapter); return true; }
                }
                D3D.Release(adapter);
            }
            return false;
        }

        // ---------------------------------------------------------------- shaders / resources
        private const string Hlsl = @"
Texture2D<float4> Color : register(t0);
Texture2D<float>  Depth : register(t1);
Texture2D<float>  Depth2 : register(t2);   // read-ahead: the next depth map in time (blend weight R1.w); smoothing radius R0.w
SamplerState Lin : register(s0);
cbuffer P : register(b0)
{
    float Strength; float Convergence; float Swap; float Mode;
    float2 Cursor; float CursorOn; float CursorR;
    float2 DstTexel; float2 Pad;
    float2 Head; float LookAround; float Aspect;
    float4 R0; float4 R1; float4 R2;   // world-from-head rotation (rows)
    float4 Scr;                         // distance, width, height (m), enabled
    float4 Fov;                         // tan(half hfov), tan(half vfov), half IPD (m), -
    float4 HeadP;                       // head position (m)
};
// Virtual screen: intersect this eye's pixel ray with a plane fixed in the room → texture coordinate on the screen.
float2 Plane(float2 uvEye, float side, out bool inside)
{
    float3 d = normalize(float3((uvEye.x * 2 - 1) * Fov.x, (1 - uvEye.y * 2) * Fov.y, -1));
    float3 dw = float3(dot(R0.xyz, d), dot(R1.xyz, d), dot(R2.xyz, d));
    float3 eo = float3(-side * Fov.z, 0, 0);
    float3 ew = float3(dot(R0.xyz, eo), dot(R1.xyz, eo), dot(R2.xyz, eo)) + HeadP.xyz;
    inside = false;
    if (dw.z > -1e-4) return float2(0, 0);
    float t = (-Scr.x - ew.z) / dw.z;
    float3 p = ew + t * dw;
    float2 uv = float2(p.x / Scr.y + 0.5, 0.5 - p.y / Scr.z);
    inside = all(uv >= 0) && all(uv <= 1);
    return uv;
}
struct V { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
V VS(uint id : SV_VertexID)
{
    V o; float2 t = float2((id << 1) & 2, id & 2);
    o.uv = t; o.pos = float4(t * float2(2, -2) + float2(-1, 1), 0, 1); return o;
}
// downscale desktop → model size: 4×4 bilinear taps over the destination texel (box filter, no aliasing)
float4 PSDown(V i) : SV_Target
{
    float4 c = 0;
    float2 uv = float2(i.uv.x, R2.w + i.uv.y * (1 - 2 * R2.w));   // letterbox bars cropped away
    float2 tx = DstTexel * float2(1, 1 - 2 * R2.w);
    [unroll] for (int y = 0; y < 4; y++) [unroll] for (int x = 0; x < 4; x++)
        c += Color.SampleLevel(Lin, uv + (float2(x, y) - 1.5) * 0.25 * tx, 0);
    return float4(c.zyx / 16, 1); // BGRA desktop → RGBA for the model
}
// side +1 = left eye, -1 = right eye. Backward warp with 4 fixed-point iterations. Stereo disparity plus optional
// head look-around: moving the head right makes points in front of the screen plane move left on screen, and points
// behind it move right (motion parallax). Vertical head motion works the same, scaled to equal pixels.
// Edge protection (Pad.y > 0.5): take the nearest depth within the maximum shift, so a window in front keeps its depth up to
// its border and stays intact; the unavoidable stretch at a depth jump lands in the background instead of tearing the window.
float D(float2 s)
{
    s.y = (s.y - R2.w) / (1 - 2 * R2.w);   // picture coordinates between the bars (the clamp sampler extends the edge rows into the bars)
    float d = Depth.SampleLevel(Lin, s, 0); return R1.w > 0.001 ? lerp(d, Depth2.SampleLevel(Lin, s, 0), R1.w) : d;
}
float Raw(float2 s)
{
    if (R0.w <= 0.01) return D(s);
    // 3x3 Gaussian over R0.w texels of the depth map: sharp depth steps become short ramps (less tearing at edges)
    uint w, h; Depth.GetDimensions(w, h);
    float2 t = R0.w / float2(w, h);
    return (D(s) * 4 + (D(s + float2(t.x, 0)) + D(s - float2(t.x, 0)) + D(s + float2(0, t.y)) + D(s - float2(0, t.y))) * 2
          + D(s + t) + D(s - t) + D(s + float2(t.x, -t.y)) + D(s + float2(-t.x, t.y))) / 16;
}
float DepthAt(float2 s, float r)
{
    float d = Raw(s);
    if (Pad.y > 0.5)
    {
        // a ramp, not a step: farther neighbours pull the depth less, so the background stretch is spread over ~2 shifts
        // instead of forming a sharp seam next to the window (Odyssey test: seams were visible at window borders)
        float c = d;
        [unroll] for (int i = 1; i <= 4; i++)
        {
            float2 o = float2(r * i * 0.5, 0);
            float w = 1.0 - (i - 1) * 0.22;   // 1, 0.78, 0.56, 0.34
            float n = max(D(s + o), D(s - o));
            d = max(d, lerp(c, n, w));
        }
    }
    return d;
}
float2 Warp(float2 uv, float side)
{
    float2 s = uv;
    float2 k2 = float2(side * Strength - Head.x * LookAround, Head.y * LookAround * Aspect);
    float r = abs(k2.x) * (1.0 - Convergence) + 0.002;   // largest horizontal shift (uv), plus a texel or two
    [unroll] for (int k = 0; k < 4; k++) { float d = DepthAt(s, r) - Convergence; s = uv - k2 * d; }
    return s;
}
// stereo sources: each eye takes its half of the frame (Pad.x = layout: 0 = 2D, 1 = side by side, 2 = top-bottom)
float2 EyeUV(float2 uv, float side, float lay)
{
    if (lay > 1.5) return float2(uv.x, uv.y * 0.5 + (side > 0 ? 0 : 0.5));
    return float2(uv.x * 0.5 + (side > 0 ? 0 : 0.5), uv.y);
}
float4 Shade(float2 uv, float side)
{
    // letterbox: Fov.w / HeadP.w = content scale inside the eye viewport
    float2 lb = float2(Fov.w > 0 ? Fov.w : 1, HeadP.w > 0 ? HeadP.w : 1);
    uv = (uv - 0.5) / lb + 0.5;
    if (any(uv < 0) || any(uv > 1)) return float4(0, 0, 0, 1);
    // Pad.x = input layout, +3 = flat: both eyes get the left view (2D playback, or while the format is detected)
    float lay = Pad.x; bool flat = lay > 2.5; if (flat) { lay -= 3; side = Swap > 0.5 ? -1 : 1; }
    float2 s = lay > 0.5 ? EyeUV(uv, side, lay) : (flat ? uv : Warp(uv, side));
    float4 c = Color.SampleLevel(Lin, s, 0);
    if (CursorOn > 0.5)
    {
        float2 d = (uv - Cursor) * float2(1, DstTexel.x / DstTexel.y);
        float r = length(d) / CursorR;
        if (r < 1) c = r > 0.62 ? float4(0, 0, 0, 1) : float4(1, 1, 1, 1);
    }
    return float4(c.rgb, 1);
}
float4 PSStereo(V i) : SV_Target
{
    float sideL = Swap > 0.5 ? -1 : 1;
    if (Mode > 1.5) { float d = Raw(i.uv); return float4(d, d, d, 1); }
    if (Mode > 0.5)
    {
        bool il, ir; float2 ul = i.uv, ur = i.uv;
        if (Scr.w > 0.5) { ul = Plane(i.uv, sideL, il); ur = Plane(i.uv, -sideL, ir); } else { il = true; ir = true; }
        float4 l = il ? Shade(ul, sideL) : float4(0, 0, 0, 1), r = ir ? Shade(ur, -sideL) : float4(0, 0, 0, 1);
        return float4(l.r, r.g, r.b, 1);
    }
    bool left = i.uv.x < 0.5;
    float2 uv = float2(frac(i.uv.x * 2), i.uv.y);
    float side = left ? sideL : -sideL;
    if (Scr.w > 0.5) { bool inside; float2 sp = Plane(uv, side, inside); return inside ? Shade(sp, side) : float4(0, 0, 0, 1); }
    return Shade(uv, side);
}";

        private void InitPipeline()
        {
            _vs = D3D.CreateVS(_dev, D3D.Compile(Hlsl, "VS", "vs_5_0"));
            _psDown = D3D.CreatePS(_dev, D3D.Compile(Hlsl, "PSDown", "ps_5_0"));
            _psStereo = D3D.CreatePS(_dev, D3D.Compile(Hlsl, "PSStereo", "ps_5_0"));
            _sampler = D3D.CreateSampler(_dev, new D3D.SAMPLER_DESC { Filter = 0x15, AddressU = 3, AddressV = 3, AddressW = 3, MaxLOD = float.MaxValue });
            _cb = D3D.CreateBuffer(_dev, new D3D.BUFFER_DESC { ByteWidth = 160, Usage = D3D.D3D11_USAGE_DYNAMIC, BindFlags = D3D.BIND_CONSTANT_BUFFER, CPUAccessFlags = D3D.CPU_ACCESS_WRITE });
            CreateDepthResources();
            if (_player != null) InitOsd();
        }

        /// <summary>Model-size textures: downscaled frame, read-back staging and the depth map (recreated when the depth AI starts late).</summary>
        private void CreateDepthResources()
        {
            foreach (var p in new[] { _depthSrv, _depthTex, _staging[0], _staging[1], _smallRtv, _small }) D3D.Release(p);
            ReleaseRing();
            uint mw = (uint)MW, mh = (uint)MH;
            _small = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = mw, Height = mh, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_R8G8B8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_RENDER_TARGET | D3D.BIND_SHADER_RESOURCE });
            _smallRtv = D3D.CreateRTV(_dev, _small);
            for (int i = 0; i < 2; i++)
                _staging[i] = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = mw, Height = mh, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_R8G8B8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_STAGING, CPUAccessFlags = D3D.CPU_ACCESS_READ });
            var zero = new float[mw * mh];
            fixed (float* z = zero)
                _depthTex = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = mw, Height = mh, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_R32_FLOAT, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_SHADER_RESOURCE }, z, mw * 4);
            _depthSrv = D3D.CreateSRV(_dev, _depthTex);
        }

        private float _headX, _headY; private bool _headOn;
        private readonly float[] _screenCb = new float[24];
        private System.Numerics.Quaternion _followRef = System.Numerics.Quaternion.Identity; private double _lastPoseT = double.NaN;

        /// <summary>Fills the virtual-screen constants (rotation, plane, field of view, head position) for this frame.</summary>
        private void UpdateVirtualScreen(float eyeW, float eyeH)
        {
            var s = Settings; var src = s.HeadPoseSource;
            Array.Clear(_screenCb, 0, _screenCb.Length);
            if (s.VirtualScreen == VirtualScreenMode.Off || src == null || !src.IsAvailable) { Stats.Pose = ""; return; }
            var pose = src.Current;
            var q = pose.HasOrientation ? pose.Orientation : System.Numerics.Quaternion.Identity;
            double t = _clock.Elapsed.TotalSeconds, dt = double.IsNaN(_lastPoseT) ? 0 : t - _lastPoseT; _lastPoseT = t;
            if (s.VirtualScreen == VirtualScreenMode.Follow)
            {
                float a = (float)(1 - Math.Exp(-dt / Math.Max(0.05, s.FollowSeconds)));
                _followRef = System.Numerics.Quaternion.Slerp(_followRef, q, a);
                q = System.Numerics.Quaternion.Conjugate(_followRef) * q;
            }
            else _followRef = q;
            var m = System.Numerics.Matrix4x4.CreateFromQuaternion(q);
            float[] r = { m.M11, m.M21, m.M31, 0, m.M12, m.M22, m.M32, 0, m.M13, m.M23, m.M33, 0 };
            Array.Copy(r, 0, _screenCb, 0, 12);
            float aspectEye = eyeW / Math.Max(1, eyeH);
            double tanDiag = Math.Tan(s.GlassesFov * Math.PI / 360), k = Math.Sqrt(1 + aspectEye * aspectEye);
            float srcAspect = 1f / Math.Max(0.1f, _eyeAspect);
            _screenCb[12] = s.ScreenDistance; _screenCb[13] = s.ScreenWidth; _screenCb[14] = s.ScreenWidth * srcAspect; _screenCb[15] = 1;
            _screenCb[16] = (float)(tanDiag * aspectEye / k); _screenCb[17] = (float)(tanDiag / k); _screenCb[18] = s.IpdMm / 2000f;
            if (pose.HasPosition) { _screenCb[20] = pose.PositionMm.X / 1000f; _screenCb[21] = pose.PositionMm.Y / 1000f; _screenCb[22] = pose.PositionMm.Z / 1000f; }
            Stats.Pose = pose.ToString();
        }
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        /// <summary>Makes the current head position the rest position (no look-around offset).</summary>
        public void RecenterHead() { var hs = Settings.HeadSource; if (hs != null) Settings.HeadFilter.Recenter(hs.Current); }

        private void SetConstants(float dstTexelX, float dstTexelY, bool cursorOn, float cx, float cy)
        {
            var s = Settings;
            if (D3D.Map(_ctx, _cb, D3D.MAP_WRITE_DISCARD, 0, out var m) < 0) return;
            float* p = (float*)m.pData;
            p[0] = s.Strength; p[1] = s.Convergence; p[2] = s.SwapEyes ? 1 : 0; p[3] = (float)s.Output;
            p[4] = cx; p[5] = cy; p[6] = cursorOn ? 1 : 0; p[7] = 0.006f;
            p[8] = dstTexelX; p[9] = dstTexelY; p[10] = (float)_input + (_flat || _detecting || (_input == StereoInput.Mono2D && _engine == null && _player != null) ? 3 : 0); p[11] = s.EdgeProtect ? 1 : 0;
            p[12] = _headX; p[13] = _headY; p[14] = _headOn ? s.LookAround : 0; p[15] = dstTexelX > 0 ? dstTexelY / dstTexelX : 1; // eye width / height: equal pixel shift vertically
            for (int k = 0; k < 24; k++) p[16 + k] = _screenCb[k];
            p[19] = _player != null || _engine != null ? s.DepthSmoothing : 0; // R0.w (rotation rows have no w)
            p[23] = _depthBlend;                                                // R1.w
            p[27] = _barCrop;                                                   // R2.w: letterbox bars (fraction of the height, top and bottom)
            // letterbox (only without the virtual screen, which has its own geometry)
            float sx = 1, sy = 1;
            if (_opt.Letterbox && _screenCb[15] < 0.5f && dstTexelX > 0 && dstTexelY > 0)
            {
                float outAspect = dstTexelY / dstTexelX; // eye viewport width / height
                // half-SBS displays (16:9 total, e.g. the Odyssey) stretch each eye back to full width; full-SBS (32:9 glasses) do not
                if (s.Output == StereoOutput.SideBySide && _outW < 3 * _outH) outAspect *= 2;
                if (outAspect > _eyeAspect) sx = _eyeAspect / outAspect; else sy = outAspect / _eyeAspect;
            }
            p[35] = sx; p[39] = sy; // Fov.w, HeadP.w (float index: 4 per row, Fov = row 8, HeadP = row 9)
            D3D.Unmap(_ctx, _cb);
        }

        // ---------------------------------------------------------------- main loop
        private void Loop()
        {
            byte* info = stackalloc byte[64];
            int staged = -1, next = 0, caps = 0, outs = 0;
            bool fresh = false, aheadFresh = false;
            var stagedPts = new double[2];
            var fpsClock = Stopwatch.StartNew();
            while (!_stop)
            {
                while (PeekMessageW(out var msg, IntPtr.Zero, 0, 0, 1))
                {
                    if (_player != null && msg.hwnd == _hwnd) PlayerMessage(msg.message, msg.wParam, msg.lParam);
                    TranslateMessage(ref msg); DispatchMessageW(ref msg);
                }
                if (!IsWindow(_hwnd)) break;

                int hr;
                if (_player != null)
                {
                    // 1. video frame from the media engine
                    if (_player.RefreshSize()) PlayerSizeChanged();
                    if (_player.TransferFrame(_desk, Stats.SourceWidth, Stats.SourceHeight)) { caps++; fresh = true; }
                    PlayerKeys();
                    aheadFresh = AheadTick();
                    goto haveFrame;
                }
                // 1. capture (non-blocking; the swap chain's vsync paces the loop)
                hr = D3D.AcquireNextFrame(_dup, Settings.VSync ? 0u : 1u, info, out var res);
                Stats.LastAcquireHr = hr; Stats.Loops++; if (hr == D3D.DXGI_ERROR_WAIT_TIMEOUT) Stats.Timeouts++;
                if (hr >= 0)
                {
                    if (D3D.QI(res, D3D.IID_ID3D11Texture2D, out var tex) >= 0)
                    {
                        if (_desk == IntPtr.Zero)
                        {
                            var d = D3D.TextureDesc(tex);
                            d.Usage = D3D.D3D11_USAGE_DEFAULT; d.BindFlags = D3D.BIND_SHADER_RESOURCE; d.CPUAccessFlags = 0; d.MiscFlags = 0; d.MipLevels = 1; d.ArraySize = 1;
                            _desk = D3D.CreateTexture2D(_dev, d); _deskSrv = D3D.CreateSRV(_dev, _desk);
                        }
                        D3D.CopyResource(_ctx, _desk, tex);
                        D3D.Release(tex);
                        caps++; fresh = true;
                    }
                    D3D.Release(res);
                    D3D.ReleaseFrame(_dup);
                }
                else if (hr == D3D.DXGI_ERROR_ACCESS_LOST)
                {
                    D3D.Release(_dup); _dup = IntPtr.Zero;
                    try { _dup = D3D.DuplicateOutput(_output1, _dev); } catch { Thread.Sleep(200); continue; } // mode change / secure desktop
                }
                else if (hr != D3D.DXGI_ERROR_WAIT_TIMEOUT) D3D.Check(hr, "AcquireNextFrame");
                if (_desk == IntPtr.Zero) { Thread.Sleep(5); continue; }
                haveFrame:
                if (_player != null)
                {
                    if (_pendingMode is string pm && _player != null) { _pendingMode = null; ApplyMode(pm); }
                    if (_detecting) DetectStep(fresh);
                    if (_pendingEngine != null && _pendingEngine.IsCompleted) AdoptEngine();
                }
                if (_player != null && _input == StereoInput.Mono2D && !_detecting && fresh) LetterboxStep();
                if (_engine == null) goto render; // stereo input: no depth

                // 2. read back last frame's model image (one frame late, so Map never stalls the GPU) and hand it to the worker
                bool busy; lock (_lock) busy = _workerBusy || _inputReady;
                if (staged >= 0 && !busy)
                {
                    if (D3D.Map(_ctx, _staging[staged], D3D.MAP_READ, 0, out var m) >= 0)
                    {
                        int rowBytes = MW * 4;
                        fixed (byte* dst = _rgba)
                            for (int y = 0; y < MH; y++)
                                Buffer.MemoryCopy((byte*)m.pData + y * m.RowPitch, dst + y * rowBytes, rowBytes, rowBytes);
                        D3D.Unmap(_ctx, _staging[staged]);
                        lock (_lock) { _inputReady = true; _inputPts = stagedPts[staged]; }
                        _wake.Set();
                    }
                    staged = -1;
                }

                // 3. downscale the new desktop frame for the model (only when the worker can take it soon)
                bool ahead = AheadActive;
                if ((ahead ? aheadFresh : fresh) && staged < 0 && !busy)
                {
                    SetConstants(1f / MW, 1f / MH, false, 0, 0);
                    D3D.RSSetViewport(_ctx, new D3D.VIEWPORT { W = MW, H = MH, MaxZ = 1 });
                    D3D.OMSetRT(_ctx, _smallRtv);
                    BindCommon(_psDown);
                    if (ahead) D3D.PSSetSRVs(_ctx, _aheadSrv, IntPtr.Zero); // the read-ahead frame instead of the shown one
                    D3D.Draw(_ctx, 3);
                    D3D.PSSetSRVs(_ctx, IntPtr.Zero, IntPtr.Zero);
                    D3D.CopyResource(_ctx, _staging[next], _small);
                    stagedPts[next] = ahead ? _aheadPts : -1;
                    staged = next; next ^= 1; fresh = false; aheadFresh = false;
                }

                // 4. newest depth → GPU
                lock (_lock)
                {
                    if (_depthNew)
                    {
                        if (ahead && _readyPts >= 0) StoreAheadDepth(_depthReady, _readyPts);
                        else fixed (float* d = _depthReady) D3D.UpdateSubresource(_ctx, _depthTex, d, (uint)MW * 4);
                        _depthNew = false;
                    }
                }

                render:
                // 5. optional head-tracked look-around
                var hs = Settings.HeadSource;
                _headOn = Settings.HeadTracking && hs != null && hs.IsAvailable;
                if (_headOn)
                {
                    var hp = hs.Current;
                    (_headX, _headY) = Settings.HeadFilter.Update(hp, _clock.Elapsed.TotalSeconds);
                    if (!Settings.LookAroundVertical) _headY = 0;
                    Stats.HeadX = _headX; Stats.HeadY = _headY; Stats.HeadActive = hp.Valid;
                }
                else { _headX = _headY = 0; Stats.HeadActive = false; }

                // 6. stereo output
                if (_player != null) { PlayerResize(); UpdateOsd(); if (!AheadActive) { _depthUse2 = IntPtr.Zero; _depthBlend = 0; } _depthUse = AheadActive ? AheadDepthFor(_player.Position) : IntPtr.Zero; if (!AheadActive) Stats.DepthInfo = $"no read-ahead: buffer {_opt.DepthBuffer}, engine {_engine != null}, input {_input}, flat {_flat}, decoder {(_ahead != null ? "ready" : _aheadTask != null ? "opening" : "none")}"; }
                bool cur = false; float cx = 0, cy = 0;
                if (_player == null && Settings.DrawCursor && GetCursorPos(out var pt) && pt.X >= _srcRect.Left && pt.X < _srcRect.Right && pt.Y >= _srcRect.Top && pt.Y < _srcRect.Bottom)
                { cur = true; cx = (pt.X - _srcRect.Left) / (float)(_srcRect.Right - _srcRect.Left); cy = (pt.Y - _srcRect.Top) / (float)(_srcRect.Bottom - _srcRect.Top); }
                float eyeW = Settings.Output == StereoOutput.SideBySide ? _outW / 2f : _outW;
                UpdateVirtualScreen(eyeW, _outH);
                SetConstants(1f / eyeW, 1f / _outH, cur, cx, cy);
                bool weave = _weaver != null && _sbsRtv != IntPtr.Zero && !(_player != null && Unwoven2D);
                // 3D off on the Odyssey: the panel shows 2D; a double-width viewport puts the left view over the whole window
                D3D.RSSetViewport(_ctx, new D3D.VIEWPORT { W = _player != null && Unwoven2D ? _outW * 2 : _outW, H = _outH, MaxZ = 1 });
                if (weave && Settings.Output != StereoOutput.SideBySide) Settings.Output = StereoOutput.SideBySide;
                D3D.OMSetRT(_ctx, weave ? _sbsRtv : _backRtv);
                BindCommon(_psStereo);
                D3D.Draw(_ctx, 3);
                D3D.PSSetSRVs(_ctx, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero); // unbind before the next copy into the desktop texture
                if (_player != null) DrawOsd(weave ? _sbsRtv : _backRtv); // controls floating in front of the picture, in both eyes
                if (weave) { D3D.OMSetRT(_ctx, _backRtv); _weaver.Weave(); } // LeiaSR weaves _sbs into the back buffer
                var snap = Interlocked.Exchange(ref _snapshotPath, null);
                if (snap != null) SaveBackBuffer(snap);
                hr = D3D.Present(_swap, Settings.VSync ? 1u : 0u, 0);
                if (hr < 0) D3D.Check(hr, "Present");
                outs++;

                if (fpsClock.Elapsed.TotalSeconds >= 1)
                {
                    double t = fpsClock.Elapsed.TotalSeconds;
                    Stats.CaptureFps = caps / t; Stats.OutputFps = outs / t; caps = outs = 0; fpsClock.Restart();
                }
            }
        }

        /// <summary>Diagnostic: duplicate every output and report what AcquireNextFrame returns.</summary>
        public static string ProbeCapture(int timeoutMs = 500, int tries = 4)
        {
            var sb = new System.Text.StringBuilder();
            SetThreadDpiAwarenessContext((IntPtr)(-4));
            IntPtr f = D3D.CreateFactory();
            byte* info = stackalloc byte[64];
            for (uint a = 0; D3D.EnumAdapters1(f, a, out var adapter) >= 0; a++)
            {
                sb.AppendLine("adapter " + a + ": " + D3D.AdapterName(adapter));
                for (uint o = 0; D3D.EnumOutputs(adapter, o, out var output) >= 0; o++)
                {
                    var d = D3D.OutputDesc(output);
                    sb.Append($"  output {o}: {d.DeviceName} {d.Desktop.Left},{d.Desktop.Top} {d.Desktop.Right - d.Desktop.Left}x{d.Desktop.Bottom - d.Desktop.Top} attached={d.Attached} rot={d.Rotation}: ");
                    IntPtr o1 = IntPtr.Zero, dev = IntPtr.Zero, ctx = IntPtr.Zero, dup = IntPtr.Zero;
                    try
                    {
                        D3D.Check(D3D.QI(output, D3D.IID_IDXGIOutput1, out o1), "IDXGIOutput1");
                        (dev, ctx) = D3D.CreateDevice(adapter);
                        dup = D3D.DuplicateOutput(o1, dev);
                        for (int i = 0; i < tries; i++)
                        {
                            int hr = D3D.AcquireNextFrame(dup, (uint)timeoutMs, info, out var res);
                            sb.Append($"[0x{hr:X8} acc={*(uint*)(info + 16)} t={*(long*)info}] ");
                            if (hr >= 0) { D3D.Release(res); D3D.ReleaseFrame(dup); }
                        }
                    }
                    catch (Exception ex) { sb.Append(ex.Message); }
                    sb.AppendLine();
                    D3D.Release(dup); D3D.Release(ctx); D3D.Release(dev); D3D.Release(o1); D3D.Release(output);
                }
                D3D.Release(adapter);
            }
            D3D.Release(f);
            return sb.ToString();
        }

        // ---------------------------------------------------------------- snapshot (the output window is excluded from screen capture)
        private string _snapshotPath;
        public event Action<string> SnapshotSaved;
        /// <summary>Saves the next output frame (exactly what is presented) as a 32-bit BMP.</summary>
        public void RequestSnapshot(string path) => _snapshotPath = path;

        private void SaveBackBuffer(string path)
        {
            try
            {
                var st = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = _outW, Height = _outH, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_STAGING, CPUAccessFlags = D3D.CPU_ACCESS_READ });
                D3D.CopyResource(_ctx, st, _sbs != IntPtr.Zero ? _sbs : _back); // when weaving: the side-by-side image before weaving
                if (D3D.Map(_ctx, st, D3D.MAP_READ, 0, out var m) >= 0)
                {
                    int w = (int)_outW, h = (int)_outH, size = w * h * 4;
                    using (var fs = File.Create(path))
                    using (var bw = new BinaryWriter(fs))
                    {
                        bw.Write((ushort)0x4D42); bw.Write(54 + size); bw.Write(0); bw.Write(54);
                        bw.Write(40); bw.Write(w); bw.Write(-h); bw.Write((ushort)1); bw.Write((ushort)32); bw.Write(0); bw.Write(size); bw.Write(2835); bw.Write(2835); bw.Write(0); bw.Write(0);
                        var row = new byte[w * 4];
                        for (int y = 0; y < h; y++) { Marshal.Copy((IntPtr)((byte*)m.pData + y * m.RowPitch), row, 0, row.Length); bw.Write(row); }
                    }
                    D3D.Unmap(_ctx, st);
                }
                D3D.Release(st);
                SnapshotSaved?.Invoke(path);
            }
            catch (Exception ex) { Failed?.Invoke(ex); }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
        private readonly bool[] _keyWas = new bool[256];
        private bool KeyPressed(int vk) { bool down = (GetAsyncKeyState(vk) & 0x8000) != 0; bool edge = down && !_keyWas[vk]; _keyWas[vk] = down; return edge; }

        /// <summary>Player shortcuts while the player window has focus: Space pause, left/right 10 s, up/down volume, M mute, F full screen, C subtitles, S swap eyes, Esc window / close.</summary>
        private void PlayerKeys()
        {
            bool focus = GetForegroundWindow() == _hwnd;
            int[] keys = { 0x20, 0x25, 0x27, 0x26, 0x28, 0x4D, 0x1B, 0x46, 0x7B, 0x43, 0x53 };
            foreach (var k in keys)
            {
                bool p = KeyPressed(k); if (!focus || !p) continue;
                switch (k)
                {
                    case 0x20: _player.TogglePause(); break;
                    case 0x25: _player.Seek(_player.Position - 10); break;
                    case 0x27: _player.Seek(_player.Position + 10); break;
                    case 0x26: _player.Volume += 0.1; break;
                    case 0x28: _player.Volume -= 0.1; break;
                    case 0x4D: _player.Muted = !_player.Muted; break;
                    case 0x1B: if (_full) SetFullScreen(false); else _stop = true; break;
                    case 0x46: SetFullScreen(!_full); break;
                    case 0x43: ToggleSubtitles(); break;                                                       // C
                    case 0x53: Settings.SwapEyes = !Settings.SwapEyes; _pendingToast = Settings.SwapEyes ? "Eyes swapped" : "Eyes normal"; break; // S
                    case 0x7B: RequestSnapshot(PlayerSnapshotPath()); _pendingToast = "Snapshot saved (side by side)"; break; // F12
                }
                PlayerActivity(k == 0x26 || k == 0x28 ? "Volume " + (int)Math.Round(_player.Volume * 100) + " %" : null);
            }
        }

        private void BindCommon(IntPtr ps)
        {
            D3D.IASetInputLayout(_ctx, IntPtr.Zero);
            D3D.IASetTopology(_ctx, 4);
            D3D.VSSetShader(_ctx, _vs);
            D3D.PSSetShader(_ctx, ps);
            D3D.PSSetSampler(_ctx, _sampler);
            D3D.PSSetCB(_ctx, _cb);
            var d1 = _depthUse != IntPtr.Zero ? _depthUse : _depthSrv;
            D3D.PSSetSRVs(_ctx, _deskSrv, d1, _depthUse2 != IntPtr.Zero ? _depthUse2 : d1);
        }
        private IntPtr _depthUse, _depthUse2; private float _depthBlend;

        private void Cleanup()
        {
            if (_hidCursor) { _hidCursor = false; Native.SystemCursor.Restore(); }
            CleanupPlayer();
            try { _weaver?.Dispose(); } catch { }   // before the device: the weaver holds D3D objects
            _weaver = null;
            foreach (var p in new[] { _sbsSrv, _sbsRtv, _sbs }) D3D.Release(p);
            _sbsSrv = _sbsRtv = _sbs = IntPtr.Zero;
            foreach (var p in new[] { _backRtv, _back, _swap, _depthSrv, _depthTex, _staging[0], _staging[1], _smallRtv, _small, _deskSrv, _desk, _cb, _sampler, _psStereo, _psDown, _vs, _dup, _ctx, _dev, _output1, _adapter, _factory })
                D3D.Release(p);
            _backRtv = _back = _swap = _depthSrv = _depthTex = _smallRtv = _small = _deskSrv = _desk = _cb = _sampler = _psStereo = _psDown = _vs = _dup = _ctx = _dev = _output1 = _adapter = _factory = IntPtr.Zero;
            _staging[0] = _staging[1] = IntPtr.Zero;
            if (_hwnd != IntPtr.Zero && IsWindow(_hwnd)) DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
            _engine?.Dispose(); _engine = null;
            _player?.Dispose(); _player = null;
        }
    }
}
