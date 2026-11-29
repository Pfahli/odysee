using System.Diagnostics;
using System.Runtime.InteropServices;
using OdySee.Convert.Native;

namespace OdySee.Convert
{
    /// <summary>One film or episode in the library (poster pixels are BGRA, decoded by the hub).</summary>
    public sealed class LibraryItem
    {
        public string Title, Meta, Overview, File;
        public byte[] Poster; public int PosterW, PosterH;
        /// <summary>Loads the backdrop (BGRA, width, height) on a worker thread; null if there is none.</summary>
        public Func<(byte[] bgra, int w, int h)?> LoadBackdrop;
        /// <summary>Loads the title logo (BGRA with transparency) on a worker thread; null if there is none. Shown by the showcase layout.</summary>
        public Func<(byte[] bgra, int w, int h)?> LoadLogo;
        public object Tag;
        /// <summary>A video file to play silently behind the title once the focus rests on it (5-10 min in); <see cref="ClipFormat"/>: SBS | TB | null.</summary>
        public string Clip, ClipFormat;
        /// <summary>How much of it was watched, 0..1: a bar along the bottom of the cover (0: none).</summary>
        public float Progress;
        /// <summary>A click opens the title's page (description, info, play) instead of playing at once (films and shows).</summary>
        public bool Details;
        /// <summary>Black letterbox bars in the clip (fraction of the picture height at the top and at the bottom), cropped off.</summary>
        public float ClipBars;
        internal IntPtr PosterSrv, BackSrv, DepthSrv, LogoSrv; internal int LogoW, LogoH; internal volatile int LogoState; internal (byte[] bgra, int w, int h)? LogoData; internal int BackW, BackH; internal volatile int BackState; internal (byte[] bgra, int w, int h)? BackData; internal (byte[] d, int w, int h)? DepthData; internal double BackUsed;
    }

    public sealed class LibraryRow { public string Name; public List<LibraryItem> Items = new(); }

    public sealed class LibraryOptions
    {
        public List<LibraryRow> Rows = new();
        /// <summary>Monitor (\\.\DISPLAYn) to fill; null = primary.</summary>
        public string Monitor;
        /// <summary>Weave for the Odyssey 3D (LeiaSR); otherwise one plain view.</summary>
        public bool SrWeave;
        public int FocusRow, FocusIndex;
        public string Title = "Library";
        /// <summary>The hint line (default: how to play and leave, keyboard and controller).</summary>
        public string Hint;
        /// <summary>The 3D background world (W / controller X or Y cycles it in the view).</summary>
        public LibraryWorld World = LibraryWorld.Classic;
        /// <summary>Layout: rows (TV app), tiles (grid) or the PS3-style cross bar (S / controller X cycles it in the view).</summary>
        public LibraryStyle Style = LibraryStyle.Rows;
        /// <summary>Head tracking: the background world follows the head as through a window (needs the SR eye tracking).</summary>
        public bool HeadTracking = true;
        /// <summary>How strongly the interface stands out in 3D: every element's depth times this (1 = as designed, 0 = flat).</summary>
        public volatile float Depth = 1f;
        /// <summary>The screen plane: added to every element's depth in 1/1000 of the width (positive = the whole interface comes out of the screen).</summary>
        public volatile float Convergence = 0f;
        /// <summary>Turns a backdrop into 3D: returns a depth map (bytes, 255 = near) for a BGRA picture, or null. Runs on a worker thread.</summary>
        public Func<byte[], int, int, (byte[] d, int w, int h)?> BackdropDepth;
        /// <summary>Without weaving: show one eye (-1 / 1) instead of the centre view (for checks and snapshots).</summary>
        public int PreviewEye;
        /// <summary>Show the library flat (both eyes the same); D / controller View / the 3D switch in the view toggles it.</summary>
        public bool Flat;
        /// <summary>Embedded: the view is a child of this window (the Hub's window mode) and follows its size; flat, the Windows pointer, Esc does not close it.</summary>
        public IntPtr ParentWindow;
        /// <summary>Autoplay background: the selected video plays silently behind its title (can change while the view runs).</summary>
        public volatile bool BackgroundClips = true;
        /// <summary>The background worlds (W / controller Y switches them); off for now: the plain background.</summary>
        public bool Worlds;
        /// <summary>The sections menu (top left): the window's sidebar; <see cref="Section"/> is this view's own id.</summary>
        public List<LibrarySection> Sections = new();
        public string Section;
        /// <summary>Describes a section's settings page for the view (called on a worker thread); null: the section opens in the window.</summary>
        public Func<string, PageModel> LoadPage;
        /// <summary>Applies a change on a page (section id, row handle, value) to the window's control and returns the page read back.</summary>
        public Func<string, int, double, PageModel> PageAction;
        /// <summary>
        /// The focused title's own page (I / controller Y / right click): artwork, hide, remove. Called on a worker thread; null =
        /// no page for this title. <see cref="ItemPageAction"/> applies a choice (item, row handle, value) and returns the page to
        /// show next, or null to close it.
        /// </summary>
        public Func<LibraryItem, PageModel> ItemPage;
        public Func<LibraryItem, int, double, PageModel> ItemPageAction;
    }

    /// <summary>
    /// Full-screen media library in the style of a TV app, rendered for both eyes: the backdrop of the selected title sits slightly
    /// behind the screen, title and summary on the screen plane, poster rows below; the selected poster grows and comes forward.
    /// Arrow keys / mouse / wheel to move, Enter or click to play, Esc to leave. Raw D3D11, the same weaver as the player.
    /// </summary>
    public sealed unsafe partial class LibraryView
    {
        public event Action<LibraryItem> PlayRequested;
        /// <summary>The user switched the background world in the view (to remember it).</summary>
        public event Action<LibraryWorld> WorldChanged;
        /// <summary>The user switched the layout in the view (to remember it).</summary>
        public event Action<LibraryStyle> StyleChanged;
        /// <summary>The user switched the library display between 3D (true) and flat (false), to switch the lens and remember it.</summary>
        public event Action<bool> ThreeDChanged;
        /// <summary>A section was picked in the menu (its id); the host switches views or opens the page in the window.</summary>
        public event Action<string> SectionRequested;
        public bool Is3D => !_opt.Flat;
        public LibraryWorld World => _opt.World;
        public event Action Closed;
        public event Action<Exception> Failed;
        public int FocusRow => _fr;
        public int FocusIndex => _fi;
        public string Weaver { get; private set; }
        /// <summary>Saves the next frame (side by side when woven) as a BMP (F12 does the same).</summary>
        public void RequestSnapshot(string path) => _snapshot = path;
        private string _snapshot;
        private void SaveSnapshot(IntPtr tex, string path)
        {
            try
            {
                var st = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = _outW, Height = _outH, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_STAGING, CPUAccessFlags = D3D.CPU_ACCESS_READ });
                D3D.CopyResource(_ctx, st, tex);
                if (D3D.Map(_ctx, st, D3D.MAP_READ, 0, out var m) >= 0)
                {
                    int w = (int)_outW, h = (int)_outH, size = w * h * 4;
                    using var bw = new BinaryWriter(System.IO.File.Create(path));
                    bw.Write((ushort)0x4D42); bw.Write(54 + size); bw.Write(0); bw.Write(54); bw.Write(40); bw.Write(w); bw.Write(-h); bw.Write((ushort)1); bw.Write((ushort)32); bw.Write(0); bw.Write(size); bw.Write(2835); bw.Write(2835); bw.Write(0); bw.Write(0);
                    var row = new byte[w * 4];
                    for (int y = 0; y < h; y++) { Marshal.Copy((IntPtr)((byte*)m.pData + y * m.RowPitch), row, 0, row.Length); bw.Write(row); }
                    D3D.Unmap(_ctx, st);
                }
                D3D.Release(st);
            }
            catch { }
        }

        private readonly LibraryOptions _opt;
        private Thread _thread; private volatile bool _stop;
        private int _fr, _fi;
        private readonly Gamepad _pad = new Gamepad();   // controller: D-pad / stick, A play, B close, LB/RB page

        /// <summary>The view's options (depth and convergence can be changed while it runs).</summary>
        public LibraryOptions Options => _opt;

        public LibraryView(LibraryOptions opt) { _opt = opt; _fr = Math.Clamp(opt.FocusRow, 0, Math.Max(0, opt.Rows.Count - 1)); _fi = opt.FocusIndex; ClampFocus(); }

        public void Start() { _stop = false; _thread = new Thread(Run) { IsBackground = true, Name = "OdySee library" }; _thread.SetApartmentState(ApartmentState.STA); _thread.Start(); }
        public void Stop() { _stop = true; if (_thread != null && Thread.CurrentThread != _thread) _thread.Join(3000); }

        // ---------------------------------------------------------------- win32
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct WNDCLASSEX { public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra; public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string lpszMenuName, lpszClassName; public IntPtr hIconSm; }
        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public D3D.RECT rcMonitor, rcWork; public uint dwFlags; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEX c);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool PeekMessageW(out MSG m, IntPtr h, uint min, uint max, uint remove);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG m);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG m);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out D3D.RECT r);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr h, ref POINT p);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] private static extern IntPtr SetCursor(IntPtr c);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr h);
        [DllImport("user32.dll")] private static extern short GetKeyState(int vk);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] private static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hgt, bool repaint);
        private bool Embedded => _opt.ParentWindow != IntPtr.Zero;
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
        [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT p, uint f);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr m, ref MONITORINFO mi);
        [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int i);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string n);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr m, string n);
        private static ushort _cls;

        // ---------------------------------------------------------------- state
        private IntPtr _factory, _adapter, _dev, _ctx, _swap, _hwnd, _back, _backRtv, _vs, _ps, _cb, _sampler, _blend;
        private IntPtr _sbs, _sbsRtv, _sbsSrv, _heroText, _heroSrv, _labels, _labelsSrv, _white, _whiteSrv;
        private Native.SrWeaver _weaver;
        private LibraryWorlds.Renderer _worldR;
        private uint _outW, _outH;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastT;
        private float _scrollRow, _focusAnim;
        private readonly Dictionary<int, float> _scrollX = new();
        private LibraryItem _heroItem, _heroPrev; private float _heroFade = 1;
        /// <summary>
        /// The previous title's backdrop under the cross-fade: kept while the focused one has (or still loads) its own, faded out
        /// when it has none (Minecraft without Steam art: the plain background, not the game before it).
        /// </summary>
        private float PrevBackAlpha => _heroItem == null || _heroItem.BackSrv != IntPtr.Zero || _heroItem.BackState is -1 or 1 ? 1 : 1 - _heroFade;
        private int _heroFor = -1;
        private int _mouseX = -1, _mouseY = -1; private bool _inside; private double _lastMouseMove, _edgeNext;
        private readonly List<(LibraryItem item, int row, int idx, float x0, float y0, float x1, float y1)> _hits = new();
        private const int HeroW = 1600, HeroH = 640, LabelH = 64;

        /// <summary>Translates the view's own words (row names, hints, page labels) into the UI language; set by the host. Titles and descriptions are not passed through it.</summary>
        public static Func<string, string> Tr = s => s;

        private LibraryItem Focused => _fr < _opt.Rows.Count && _fi < _opt.Rows[_fr].Items.Count ? _opt.Rows[_fr].Items[_fi] : null;

        private void ClampFocus()
        {
            if (_opt.Rows.Count == 0) { _fr = _fi = 0; return; }
            _fr = Math.Clamp(_fr, 0, _opt.Rows.Count - 1);
            _fi = Math.Clamp(_fi, 0, Math.Max(0, _opt.Rows[_fr].Items.Count - 1));
        }

        private void Run()
        {
            try
            {
                // full screen: per-monitor (native pixels on the Odyssey). Embedded: the same awareness as the Hub window it sits in
                // (WPF, system aware): on a monitor whose scaling differs from the main one the two otherwise measure differently
                // and the picture covers only part of the window (black / white edges, seen by a tester on a non-3D monitor)
                SetThreadDpiAwarenessContext(Embedded && GetWindowDpiAwarenessContext(_opt.ParentWindow) is var pc && pc != IntPtr.Zero ? pc : (IntPtr)(-4));
                InitDevice(); InitWindow(); InitPipeline();
                Loop();
            }
            catch (Exception ex) { if (!_stop) try { Failed?.Invoke(ex); } catch { } }
            finally { Cleanup(); try { Closed?.Invoke(); } catch { } }
        }

        private void InitDevice()
        {
            _factory = D3D.CreateFactory();
            D3D.Check(D3D.EnumAdapters1(_factory, 0, out _adapter), "EnumAdapters1");
            (_dev, _ctx) = D3D.CreateDevice(_adapter);
        }

        private D3D.RECT MonitorRect()
        {
            if (_opt.Monitor != null)
                for (uint a = 0; D3D.EnumAdapters1(_factory, a, out var ad) >= 0; a++)
                {
                    for (uint o = 0; D3D.EnumOutputs(ad, o, out var op) >= 0; o++)
                    {
                        var d = D3D.OutputDesc(op); D3D.Release(op);
                        if (string.Equals(d.DeviceName, _opt.Monitor, StringComparison.OrdinalIgnoreCase)) { D3D.Release(ad); return d.Desktop; }
                    }
                    D3D.Release(ad);
                }
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfoW(MonitorFromPoint(default, 1), ref mi);
            return mi.rcMonitor;
        }

        private void InitWindow()
        {
            if (_cls == 0)
            {
                var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), style = 0x8, lpfnWndProc = GetProcAddress(GetModuleHandleW("user32.dll"), "DefWindowProcW"), hInstance = GetModuleHandleW(null), hbrBackground = GetStockObject(4), lpszClassName = "OdySeeLibrary3D" };
                _cls = RegisterClassExW(ref wc);
            }
            if (Embedded)
            {
                GetClientRect(_opt.ParentWindow, out var pr);
                // WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS, filling the host
                _hwnd = CreateWindowExW(0, "OdySeeLibrary3D", "OdySee " + _opt.Title, 0x40000000 | 0x10000000 | 0x04000000, 0, 0, Math.Max(1, pr.Right - pr.Left), Math.Max(1, pr.Bottom - pr.Top), _opt.ParentWindow, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
                if (_hwnd == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx (child) failed");
            }
            else
            {
                var r = MonitorRect();
                _hwnd = CreateWindowExW(0, "OdySeeLibrary3D", "OdySee " + _opt.Title, 0x80000000 | 0x10000000, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
                if (_hwnd == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx failed");
                SetForegroundWindow(_hwnd);
            }
            GetClientRect(_hwnd, out var cr);
            _outW = (uint)Math.Max(1, cr.Right - cr.Left); _outH = (uint)Math.Max(1, cr.Bottom - cr.Top);
            D3D.Check(D3D.QI(_factory, D3D.IID_IDXGIFactory2, out var f2), "IDXGIFactory2");
            var sd = new D3D.SWAP_CHAIN_DESC1 { Width = _outW, Height = _outH, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, BufferUsage = 0x20, BufferCount = 2, SwapEffect = 4 };
            _swap = D3D.CreateSwapChainForHwnd(f2, _dev, _hwnd, sd); D3D.Release(f2);
            _back = D3D.GetBuffer(_swap); _backRtv = D3D.CreateRTV(_dev, _back);
            if (_opt.SrWeave)
            {
                _sbs = Tex(_outW, _outH, null, true); _sbsRtv = D3D.CreateRTV(_dev, _sbs); _sbsSrv = D3D.CreateSRV(_dev, _sbs);
                EnsureWeaver();
                if (_weaver == null && !_opt.Flat) Weaver = "not weaving (the LeiaSR weaver did not start)";
            }
        }

        private IntPtr Tex(uint w, uint h, byte[] bgra, bool rt = false)
        {
            var d = new D3D.TEXTURE2D_DESC { Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_SHADER_RESOURCE | (rt ? D3D.BIND_RENDER_TARGET : 0) };
            if (bgra == null) return D3D.CreateTexture2D(_dev, d);
            fixed (byte* p = bgra) return D3D.CreateTexture2D(_dev, d, p, w * 4);
        }
        private IntPtr Srv(uint w, uint h, byte[] bgra, out IntPtr tex) { tex = Tex(w, h, bgra); var s = D3D.CreateSRV(_dev, tex); D3D.Release(tex); return s; }

        // ---------------------------------------------------------------- shaders
        private const string Hlsl = @"
Texture2D<float4> Tex : register(t0);
Texture2D<float4> Dep : register(t1);   // depth of a backdrop (kind 6)
SamplerState Lin : register(s0);
cbuffer Q : register(b0)
{
    float4 Rect;   // x0, y0, x1, y1 in the eye viewport (0..1)
    float4 UV;     // texture rectangle
    float4 P0;     // kind, alpha, corner radius (eye heights), eye aspect
    float4 Col;    // colour (solid, text, ring, gradient)
    float4 P1;     // gradient: direction, from, to; ring width; P1.w = pixel size (eye heights)
    float4 QX;     // free quad (coverflow): x of the 4 corners (TL, TR, BL, BR), already projected; QW.x > 0 enables it
    float4 QY;     //   y of the 4 corners
    float4 QW;     //   perspective w of the 4 corners (the GPU then maps the texture perspective-correct)
};
struct V { float4 pos : SV_Position; float2 uv : TEXCOORD0; float2 lp : TEXCOORD1; };
V VS(uint id : SV_VertexID)
{
    float2 c[6] = { float2(0, 0), float2(1, 0), float2(0, 1), float2(0, 1), float2(1, 0), float2(1, 1) };
    float2 t = c[id]; float2 e = lerp(Rect.xy, Rect.zw, t);
    V o; o.pos = float4(e.x * 2 - 1, 1 - e.y * 2, 0, 1); o.uv = lerp(UV.xy, UV.zw, t); o.lp = t;
    if (QW.x > 0)
    {
        int k = (int)(t.x + t.y * 2); float w = QW[k];
        o.pos = float4((QX[k] * 2 - 1) * w, (1 - QY[k] * 2) * w, 0, w);
    }
    return o;
}
float SdRound(float2 p, float2 h, float r) { float2 q = abs(p) - h + r; return length(max(q, 0)) + min(max(q.x, q.y), 0) - r; }
float SdTri(float2 p, float2 p0, float2 p1, float2 p2)
{
    float2 e0 = p1 - p0, e1 = p2 - p1, e2 = p0 - p2, v0 = p - p0, v1 = p - p1, v2 = p - p2;
    float2 q0 = v0 - e0 * saturate(dot(v0, e0) / dot(e0, e0)), q1 = v1 - e1 * saturate(dot(v1, e1) / dot(e1, e1)), q2 = v2 - e2 * saturate(dot(v2, e2) / dot(e2, e2));
    float s = sign(e0.x * e2.y - e0.y * e2.x);
    float2 d = min(min(float2(dot(q0, q0), s * (v0.x * e0.y - v0.y * e0.x)), float2(dot(q1, q1), s * (v1.x * e1.y - v1.y * e1.x))), float2(dot(q2, q2), s * (v2.x * e2.y - v2.y * e2.x)));
    return -sqrt(d.x) * sign(d.y);
}
float4 PS(V i) : SV_Target
{
    float2 size = float2((Rect.z - Rect.x) * P0.w, Rect.w - Rect.y);
    float2 p = (i.lp - 0.5) * size;
    float px = P1.w, aa = px * 1.4;
    float d = SdRound(p, size * 0.5, P0.z);
    float cov = saturate(0.5 - d / aa);
    int kind = (int)P0.x; float a = P0.y;
    if (kind == 0) { float3 c = Tex.SampleLevel(Lin, i.uv, 0).rgb; if (P1.y > 0) a *= saturate(1 - i.lp.y / P1.y); return float4(c, 1) * cov * a; }   // P1.y: fade out downwards (reflections)
    if (kind == 6)
    {
        // backdrop turned into 3D: every pixel shifted by its own depth (Col.x = eye side, Col.y = base shift, Col.z = depth range, in uv)
        float dd = Dep.SampleLevel(Lin, i.uv, 0).r, u = i.uv.x;
        [unroll] for (int it = 0; it < 3; it++) { u = i.uv.x + Col.x * (Col.y + (1 - dd) * Col.z); dd = Dep.SampleLevel(Lin, float2(u, i.uv.y), 0).r; }
        u = i.uv.x + Col.x * (Col.y + (1 - dd) * Col.z);
        float3 c = Tex.SampleLevel(Lin, float2(u, i.uv.y), 0).rgb; return float4(c, 1) * cov * a;
    }
    if (kind == 8) { float3 c = 0; float ws = 0; [unroll] for (int y = -6; y <= 6; y++) [unroll] for (int x = -6; x <= 6; x++) { float w = exp(-(x * x + y * y) / 18.0); c += Tex.SampleLevel(Lin, i.uv + float2(x * P1.x, y * P1.y) / 6, 0).rgb * w; ws += w; } return float4(c / ws, 1) * cov * a; }   // frosted glass: Gaussian, close taps (a sparse box showed edges behind it as stripes)
    if (kind == 7) { float4 c = Tex.SampleLevel(Lin, i.uv, 0); return float4(c.rgb * c.a, c.a) * a; }   // logo: straight alpha
    if (kind == 1) return float4(Col.rgb, 1) * Col.a * cov * a;
    if (kind == 2) { float t = Tex.SampleLevel(Lin, i.uv, 0).g; return float4(Col.rgb, 1) * t * Col.a * a; }
    if (kind == 3) { float t = P1.x > 0.5 ? i.lp.y : 1 - i.lp.x; float g = smoothstep(P1.y, P1.z, t); return float4(Col.rgb, 1) * g * Col.a * a; }
    if (kind == 4) { float r = saturate(0.5 - (abs(d + P1.y * 0.5) - P1.y * 0.5) / aa); return float4(Col.rgb, 1) * r * Col.a * a; }
    if (kind == 9)
    {
        // pointing hand (over something clickable): index finger up, palm, thumb; white with a dark rim like the arrow
        float s9 = size.y, l = i.lp.y;
        float dh = min(min(SdRound(i.lp - float2(0.36, 0.30), float2(0.085, 0.27), 0.085), SdRound(i.lp - float2(0.55, 0.70), float2(0.27, 0.25), 0.12)),
                       SdRound(i.lp - float2(0.21, 0.63), float2(0.08, 0.15), 0.08)) * s9;
        float4 o9 = float4(0, 0, 0, 1) * saturate(0.5 - (dh - s9 * 0.07) / aa) * 0.95;
        return lerp(o9, float4(1, 1, 1, 1), saturate(0.5 - dh / aa)) * a;
    }
    // 5: cursor (arrow inside the rectangle, tip at the top left)
    float2 q = i.lp * float2(1, size.y / max(size.x, 1e-5));
    float s = size.y;
    float dt = SdTri(i.lp, float2(0.02, 0.02), float2(0.02, 0.98), float2(0.70, 0.70)) * s;
    float4 o = float4(0, 0, 0, 1) * saturate(0.5 - (dt - s * 0.12) / aa) * 0.95;
    float w = saturate(0.5 - dt / aa);
    return lerp(o, float4(1, 1, 1, 1), w) * a;
}";

        private void InitPipeline()
        {
            _vs = D3D.CreateVS(_dev, D3D.Compile(Hlsl, "VS", "vs_5_0"));
            _ps = D3D.CreatePS(_dev, D3D.Compile(Hlsl, "PS", "ps_5_0"));
            _cb = D3D.CreateBuffer(_dev, new D3D.BUFFER_DESC { ByteWidth = 128, Usage = D3D.D3D11_USAGE_DYNAMIC, BindFlags = D3D.BIND_CONSTANT_BUFFER, CPUAccessFlags = D3D.CPU_ACCESS_WRITE });
            _sampler = D3D.CreateSampler(_dev, new D3D.SAMPLER_DESC { Filter = 0x15, AddressU = 3, AddressV = 3, AddressW = 3, MaxLOD = float.MaxValue });
            _blend = D3D.CreatePremultipliedBlend(_dev);
            _worldR = new LibraryWorlds.Renderer(_dev, _ctx);
            _whiteSrv = Srv(1, 1, new byte[] { 255, 255, 255, 255 }, out _);
            _heroText = Tex(HeroW, HeroH, null); _heroSrv = D3D.CreateSRV(_dev, _heroText);
            BuildLabels();
            BuildHint();
            InitStyles();
            EnsurePosters();
        }

        /// <summary>Row labels (one strip per row) and the old text hint; again when the rows change.</summary>
        private void BuildLabels()
        {
            D3D.Release(_labelsSrv); D3D.Release(_labels); _labelsSrv = _labels = IntPtr.Zero;
            int rows = Math.Max(1, _opt.Rows.Count);
            var lbl = Gdi.Render(1024, LabelH * (rows + 1), dc =>
            {
                var f = Gdi.Font(40, 600, Gdi.Label); Gdi.Select(dc, f); Gdi.Tracking(dc, 5);
                for (int r = 0; r < _opt.Rows.Count; r++) Gdi.Text(dc, Tr(_opt.Rows[r].Name ?? "").ToUpperInvariant(), 4, r * LabelH, 1020, LabelH, 0x24 | 0x8000);
                var g = Gdi.Font(25, 400, Gdi.Label); Gdi.Select(dc, g); Gdi.Tracking(dc, 2);   // the hint has to fit the 1024 px strip
                Gdi.Text(dc, _opt.Hint ?? "Enter / A: play   ·   Esc / B: back   ·   S / X: layout", 4, rows * LabelH, 1016, LabelH, 0x24 | 0x2);
                Gdi.Delete(f); Gdi.Delete(g);
            });
            _labels = Tex(1024, (uint)(LabelH * (rows + 1)), lbl); _labelsSrv = D3D.CreateSRV(_dev, _labels);
        }

        /// <summary>Poster textures (title tiles for items without a poster) for every item that has none yet.</summary>
        private void EnsurePosters()
        {
            foreach (var row in _opt.Rows)
                foreach (var it in row.Items)
                {
                    if (it.PosterSrv != IntPtr.Zero) continue;
                    if (it.Poster != null && it.PosterW > 0) it.PosterSrv = Srv((uint)it.PosterW, (uint)it.PosterH, it.Poster, out _);
                    else
                    {
                        var tile = Gdi.Render(256, 384, dc =>
                        {
                            var f = Gdi.Font(36, 700, Gdi.Display); Gdi.Select(dc, f);
                            Gdi.Text(dc, it.Title ?? "", 16, 16, 224, 352, 0x1 | 0x10 | 0x4000); // CENTER | WORDBREAK | WORD_ELLIPSIS
                            Gdi.Delete(f);
                        }, 0x30251C);
                        it.PosterSrv = Srv(256, 384, tile, out _);
                    }
                }
        }

        // ---------------------------------------------------------------- loop
        /// <summary>Embedded: the host changed size, so the window and the swap chain follow.</summary>
        private void FollowParentSize()
        {
            if (!Embedded) return;
            GetClientRect(_opt.ParentWindow, out var pr);
            uint w = (uint)Math.Max(1, pr.Right - pr.Left), h = (uint)Math.Max(1, pr.Bottom - pr.Top);
            if (w == _outW && h == _outH) return;
            MoveWindow(_hwnd, 0, 0, (int)w, (int)h, false);
            D3D.OMSetRT(_ctx, IntPtr.Zero);
            D3D.Release(_backRtv); D3D.Release(_back);
            D3D.ResizeBuffers(_swap, w, h);
            _back = D3D.GetBuffer(_swap); _backRtv = D3D.CreateRTV(_dev, _back);
            _outW = w; _outH = h;
        }

        private void Loop()
        {
            while (!_stop)
            {
                FollowParentSize();
                while (PeekMessageW(out var m, IntPtr.Zero, 0, 0, 1))
                {
                    if (m.hwnd == _hwnd) OnMessage(m.message, m.wParam, m.lParam);
                    TranslateMessage(ref m); DispatchMessageW(ref m);
                }
                if (!IsWindow(_hwnd)) break;
                foreach (var a in Embedded && GetForegroundWindow() != GetAncestor(_hwnd, 2) ? new List<Gamepad.Action>() : _pad.Poll())   // embedded: only while OdySee is the active window
                {
                    var sig = FocusSig();
                    if (!PadFirst(a)) switch (a)
                    {
                        case Gamepad.Action.Up: Nav(-1, 0); break;
                        case Gamepad.Action.Down: Nav(1, 0); break;
                        case Gamepad.Action.Left: Nav(0, -1); break;
                        case Gamepad.Action.Right: Nav(0, 1); break;
                        case Gamepad.Action.PageLeft: Page(-1); break;
                        case Gamepad.Action.PageRight: Page(1); break;
                        case Gamepad.Action.Style: NextStyle(); break;
                        case Gamepad.Action.Accept: Play(); break;
                        case Gamepad.Action.Back: if (!Embedded) _stop = true; break;   // embedded, the view is the app: nothing to leave
                        case Gamepad.Action.Menu: if (_opt.Worlds) NextWorld(); else OpenItemPage(); break;   // Y: the title's page (worlds are off)
                        case Gamepad.Action.Toggle3D: Toggle3D(); break;
                        case Gamepad.Action.PrevSection: SwitchSection(-1); break;
                        case Gamepad.Action.NextSection: SwitchSection(1); break;
                    }
                    PadSound(a, sig != FocusSig());
                }
                Update();
                Render();
                D3D.Present(_swap, 1, 0);
            }
        }

        private void OnMessage(uint msg, IntPtr wp, IntPtr lp)
        {
            switch (msg)
            {
                case 0x100: // key down
                {
                    var sig = FocusSig();
                    KeyDown((int)wp);
                    KeySound((int)wp, sig != FocusSig());
                    break;
                }
                case 0x200: // mouse move: focus follows the pointer
                {
                    long l = lp.ToInt64(); int mx = (short)(l & 0xFFFF), my = (short)((l >> 16) & 0xFFFF);
                    if (_mouseX >= 0 && (mx != _mouseX || my != _mouseY)) { _padMode = false; _inputSeen = true; }   // a real move (not the message Windows sends when the window appears)
                    _mouseX = mx; _mouseY = my; _lastMouseMove = _clock.Elapsed.TotalSeconds;
                    if (_menuOpen) { MenuHover(_mouseX, _mouseY); break; }
                    if (PageOpen) { PageHover(_mouseX, _mouseY); break; }
                    var h = Hit(_mouseX, _mouseY); if (h != null && h.Value.row == _fr) _fi = h.Value.idx;   // the pointer moves along the row; rows change with the wheel (or a click)
                    break;
                }
                case 0x203: { long l = lp.ToInt64(); if (WindowBarClick((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF), true)) break; break; }
                case 0x201: { long l = lp.ToInt64(); _padMode = false; if (Embedded) SetFocus(_hwnd); if (EdgeClick((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF))) break; if (!_menuOpen && TopBarClick((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF))) break; if (WindowBarClick((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF), false)) break; if (!_menuOpen && HitInfo((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF))) { ToggleHints(); break; } if (MenuClick((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF))) break; if (!HitToggle((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF)) && PageClick((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF))) break; if (HitToggle((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF))) { Toggle3D(); break; } var h = Hit((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF)); if (h != null) { _fr = h.Value.row; _fi = h.Value.idx; Play(); } break; }
                case 0x204: { long l = lp.ToInt64(); _padMode = false; if (_menuOpen) break; if (PageOpen) { PageBack(); break; } var h = Hit((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF)); if (h != null) { _fr = h.Value.row; _fi = h.Value.idx; OpenItemPage(); } break; }   // right click: the title's page
                case 0x20A: { int delta = (short)((wp.ToInt64() >> 16) & 0xFFFF); if (PageOpen) { PageWheel(delta); break; } bool shift = (wp.ToInt64() & 0x4) != 0; if (shift) Nav(0, delta > 0 ? -1 : 1); else Nav(delta > 0 ? -1 : 1, 0); break; }
                case 0x20E: { int delta = (short)((wp.ToInt64() >> 16) & 0xFFFF); Move(0, delta > 0 ? 1 : -1); break; } // horizontal wheel / tilt
            }
        }

        private void Move(int dr, int di)
        {
            if (_opt.Rows.Count == 0) return;
            if (dr != 0)
            {
                // keep the horizontal position when changing rows
                float x = _fi - (_scrollX.TryGetValue(_fr, out var sx) ? sx : 0);
                _fr = Math.Clamp(_fr + dr, 0, _opt.Rows.Count - 1);
                _fi = (int)Math.Round(x + (_scrollX.TryGetValue(_fr, out var sx2) ? sx2 : 0));
            }
            _fi += di; ClampFocus();
        }

        // ---------------------------------------------------------------- head tracking (window effect for the world)
        private float _headX, _headY;
        private void UpdateHead(float dt)
        {
            float tx = 0, ty = 0;
            if (_opt.HeadTracking && _weaver != null)
            {
                try
                {
                    var e = _weaver.Eyes();   // mm, display coordinates: origin at the screen centre, z towards the viewer
                    float hz = (e.lz + e.rz) / 2;
                    if (hz > 150 && hz < 2500)
                    {
                        tx = Math.Clamp((e.lx + e.rx) / 2 / hz, -0.5f, 0.5f);
                        ty = Math.Clamp((e.ly + e.ry) / 2 / hz, -0.4f, 0.4f);
                    }
                }
                catch { }
            }
            _headX = Approach(_headX, tx, 10, dt); _headY = Approach(_headY, ty, 10, dt);   // smooth; back to the centre when nobody is tracked
        }

        private void NextWorld()
        {
            if (!_opt.Worlds) return;
            _opt.World = (LibraryWorld)(((int)_opt.World + 1) % LibraryWorlds.All.Length);
            try { WorldChanged?.Invoke(_opt.World); } catch { }
        }

        private void Play()
        {
            var it = Focused;
            if (it == null) return;
            if (it.Details && _opt.ItemPage != null) { OpenItemPage(); return; }   // films and shows: their page first
            try { PlayRequested?.Invoke(it); } catch { }
        }

        /// <summary>Plays a title right away (the title's page uses it).</summary>
        public void PlayItem(LibraryItem it) { if (it != null) try { PlayRequested?.Invoke(it); } catch { } }

        private (LibraryItem item, int row, int idx)? Hit(int x, int y)
        {
            float u = x / (float)_outW, v = y / (float)_outH;
            for (int i = _hits.Count - 1; i >= 0; i--) { var h = _hits[i]; if (u >= h.x0 && u <= h.x1 && v >= h.y0 && v <= h.y1) return (h.item, h.row, h.idx); }
            return null;
        }

        private static float Approach(float v, float t, float k, float dt) => v + (t - v) * (1 - MathF.Exp(-k * dt));

        private void Update()
        {
            double t = _clock.Elapsed.TotalSeconds; float dt = (float)Math.Clamp(t - _lastT, 0, 0.1); _lastT = t;
            ApplyChanges();
            _scrollRow = Approach(_scrollRow, _fr, 9, dt);
            float A = Aspect();
            float pw = PosterH * (2f / 3f) / A, gap = 0.014f;
            int visible = (int)((1 - 2 * Margin) / (pw + gap));
            for (int r = 0; r < _opt.Rows.Count; r++)
            {
                int n = _opt.Rows[r].Items.Count;
                float cur = _scrollX.TryGetValue(r, out var s) ? s : 0;
                float target = cur;
                if (r == _fr) { if (_fi < cur + 1) target = Math.Max(0, _fi - 1); else if (_fi > cur + visible - 2) target = Math.Min(Math.Max(0, n - visible), _fi - visible + 2); }
                _scrollX[r] = Approach(cur, target, 10, dt);
            }
            // backdrop of the focused title, loaded in the background; cross-fade
            var f = Focused;
            if (f != null && f != _heroItem)
            {
                _heroPrev = _heroItem; _heroItem = f; _heroFade = 0; _focusAnim = 0;
                RenderHeroText(f);
                RequestBackdrop(f);
                RequestLogo(f);
            }
            UpdateClip(f, t, dt);
            UpdateMenu(dt);
            UpdatePage(t);
            if (f != null && f.LogoState == 1 && f.LogoData is { } ld) { f.LogoSrv = Srv((uint)ld.w, (uint)ld.h, ld.bgra, out _); f.LogoW = ld.w; f.LogoH = ld.h; f.LogoData = null; f.LogoState = 2; }
            if (f != null && f.BackState == 1 && f.BackData != null) { var bd = f.BackData.Value; f.BackSrv = Srv((uint)bd.w, (uint)bd.h, bd.bgra, out _); f.BackW = bd.w; f.BackH = bd.h; f.BackData = null; if (f.DepthData is { } dm) { var px = new byte[dm.w * dm.h * 4]; for (int q = 0; q < dm.d.Length; q++) px[q * 4] = px[q * 4 + 1] = px[q * 4 + 2] = px[q * 4 + 3] = dm.d[q]; f.DepthSrv = Srv((uint)dm.w, (uint)dm.h, px, out _); f.DepthData = null; } f.BackState = 2; TrimBackdrops(); }
            if (f != null) f.BackUsed = t;
            _heroFade = Math.Min(1, _heroFade + dt * 3);
            _focusAnim = Approach(_focusAnim, 1, 12, dt);
            // pointer (3D cursor when woven)
            GetCursorPos(out var sp); var cp = sp; ScreenToClient(_hwnd, ref cp);
            _inside = cp.X >= 0 && cp.Y >= 0 && cp.X < _outW && cp.Y < _outH && WindowFromPoint(sp) == _hwnd;
            if (_inside) { _mouseX = cp.X; _mouseY = cp.Y; if (!Embedded) { SetCursor(IntPtr.Zero); _cursorHand = Clickable(cp.X, cp.Y); } else EmbeddedCursor(cp.X, cp.Y); }   // embedded: the Windows pointer (resize arrows at the edges)
            // edges: resting the pointer at the left / right edge of the rows, or above them, moves on (hand pointer, no wheel)
            UpdateStyles(dt);
            UpdateHead(dt);
            if (_inside && t >= _edgeNext && _opt.Style == LibraryStyle.Rows)
            {
                float u = cp.X / (float)_outW, v = cp.Y / (float)_outH;
                int di = v > RowsTop - 0.02f ? (u < 0.03f ? -1 : u > 0.97f ? 1 : 0) : 0;
                int dr = 0;                                                  // no row change by pointer position: the wheel does that
                if (di != 0 || dr != 0) { Move(dr, di); _edgeNext = t + (dr != 0 ? 0.7 : 0.3); }
            }
        }

        private void RequestLogo(LibraryItem it)
        {
            if (it.LogoState != 0 || it.LoadLogo == null) return;
            it.LogoState = -1;
            Task.Run(() => { try { var d = it.LoadLogo(); if (d != null) { it.LogoData = TrimAlpha(d.Value); it.LogoState = 1; } else it.LogoState = 3; } catch { it.LogoState = 3; } });
        }

        /// <summary>Cuts the transparent margins off a logo, so it lines up with the text.</summary>
        private static (byte[] bgra, int w, int h) TrimAlpha((byte[] bgra, int w, int h) p)
        {
            int x0 = p.w, y0 = p.h, x1 = -1, y1 = -1;
            for (int y = 0; y < p.h; y++) for (int x = 0; x < p.w; x++) if (p.bgra[(y * p.w + x) * 4 + 3] > 12) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
            if (x1 < 0 || (x0 == 0 && y0 == 0 && x1 == p.w - 1 && y1 == p.h - 1)) return p;
            int w = x1 - x0 + 1, h = y1 - y0 + 1; var o = new byte[w * h * 4];
            for (int y = 0; y < h; y++) Buffer.BlockCopy(p.bgra, ((y0 + y) * p.w + x0) * 4, o, y * w * 4, w * 4);
            return (o, w, h);
        }

        private void RequestBackdrop(LibraryItem it)
        {
            if (it.BackState != 0 || it.LoadBackdrop == null) return;
            it.BackState = -1;
            var depth = _opt.BackdropDepth;
            Task.Run(() =>
            {
                try
                {
                    var d = it.LoadBackdrop();
                    if (d == null) { it.BackState = 3; return; }
                    if (depth != null) try { it.DepthData = depth(d.Value.bgra, d.Value.w, d.Value.h); } catch { }   // stays flat without it
                    it.BackData = d; it.BackState = 1;
                }
                catch { it.BackState = 3; }
            });
        }

        private void TrimBackdrops()
        {
            var loaded = _opt.Rows.SelectMany(r => r.Items).Distinct().Where(i => i.BackSrv != IntPtr.Zero).OrderByDescending(i => i.BackUsed).ToList();
            foreach (var i in loaded.Skip(16)) { if (i == _heroItem || i == _heroPrev) continue; D3D.Release(i.BackSrv); i.BackSrv = IntPtr.Zero; D3D.Release(i.DepthSrv); i.DepthSrv = IntPtr.Zero; i.BackState = 0; }
        }

        private void RenderHeroText(LibraryItem it)
        {
            var px = Gdi.Render(HeroW, HeroH, dc =>
            {
                var title = Gdi.Font(118, 700, Gdi.Display); var body = Gdi.Font(40, 400, Gdi.Body);
                Gdi.Select(dc, title); Gdi.Tracking(dc, -2); Gdi.Text(dc, it.Title ?? "", 0, 0, HeroW, 150, 0x24 | 0x8000);
                // the meta line as tags: each part in its own soft pill, as written; smaller until the row fits
                var parts = (it.Meta ?? "").Split('·', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(p => p.Length > 0).ToList();
                int mpx = 32; IntPtr meta; int padX = 0, gap = 0, tagH = 0; var widths = new List<int>();
                while (true)
                {
                    meta = Gdi.Font(mpx, 500, Gdi.Label); Gdi.Select(dc, meta); Gdi.Tracking(dc, 0);
                    padX = mpx * 3 / 4; gap = mpx / 3; tagH = mpx * 3 / 2 + 8;
                    widths = parts.Select(p => Gdi.Measure(dc, p) + 2 * padX).ToList();
                    if (mpx <= 22 || widths.Sum() + gap * Math.Max(0, parts.Count - 1) <= HeroW - 8) break;
                    Gdi.Select(dc, title); Gdi.Delete(meta); mpx -= 2;
                }
                int tx = 0, ty = 162 + Math.Max(0, (60 - tagH) / 2);
                for (int k = 0; k < parts.Count && tx < HeroW; k++)
                {
                    int tw = Math.Min(widths[k], HeroW - tx);
                    Gdi.Pill(dc, tx, ty, tw, tagH, 0x2A2A2A, 0x2A2A2A);   // a soft fill, no outline
                    Gdi.Text(dc, parts[k], tx, ty, tw, tagH, 0x1 | 0x4 | 0x20 | 0x8000);   // centred in the pill
                    tx += tw + gap;
                }
                Gdi.Tracking(dc, 0);
                // the rows leave room for about two lines above the first row: whole lines only, the last one ends in "…" when cut
                int bodyH = _opt.Style == LibraryStyle.Rows ? 116 : HeroH - 250;
                Gdi.Select(dc, body); Gdi.Text(dc, it.Details ? "" : it.Overview ?? "", 0, 240, (int)(HeroW * 0.92), bodyH, 0x10 | 0x2000 | 0x8000);
                Gdi.Delete(title); Gdi.Delete(meta); Gdi.Delete(body);
            });
            fixed (byte* p = px) D3D.UpdateSubresource(_ctx, _heroText, p, HeroW * 4);
            RenderShowcaseText(it);
        }

        // ---------------------------------------------------------------- drawing
        private const float PosterH = 0.25f, Margin = 0.045f, RowsTop = 0.52f, RowPitch = 0.33f, SmallRow = 0.7f;
        private float Aspect() => _outW / (float)Math.Max(1, _outH); // one eye as the viewer sees it (half-SBS stretched / single view)
        private float _side, _A;

        private void Quad(IntPtr srv, int kind, float x0, float y0, float x1, float y1, float disp, float alpha, float radius = 0, float r = 1, float g = 1, float b = 1, float ca = 1,
                          float u0 = 0, float v0 = 0, float u1 = 1, float v1 = 1, float g0 = 0, float g1 = 0, float g2 = 1)
        {
            if (alpha <= 0.003f || x1 < -0.1f || x0 > 1.1f || y1 < 0 || y0 > 1) return;
            if (kind != 3 && kind != 5 && alpha > 0.25f && disp > _cursorDisp && _inside)
            {
                // the pointer floats in front of whatever is under it (a lifted cover, a tile): note the frontmost depth there
                float mu = _mouseX / (float)_outW, mv = _mouseY / (float)_outH;
                if (mu >= x0 && mu <= x1 && mv >= y0 && mv <= y1) _cursorDisp = disp;
            }
            float sh = _side * (disp * _opt.Depth + _opt.Convergence * 0.001f);   // the player's depth and screen plane
            if (D3D.Map(_ctx, _cb, D3D.MAP_WRITE_DISCARD, 0, out var m) < 0) return;
            float* p = (float*)m.pData;
            p[0] = x0 + sh; p[1] = y0; p[2] = x1 + sh; p[3] = y1;
            p[4] = u0; p[5] = v0; p[6] = u1; p[7] = v1;
            p[8] = kind; p[9] = alpha; p[10] = radius; p[11] = _A;
            p[12] = r; p[13] = g; p[14] = b; p[15] = ca;
            p[16] = g0; p[17] = g1; p[18] = g2; p[19] = 1f / _outH;
            for (int i = 20; i < 32; i++) p[i] = 0;   // no free quad
            D3D.Unmap(_ctx, _cb);
            D3D.PSSetSRVs(_ctx, srv == IntPtr.Zero ? _whiteSrv : srv, _srv2 != IntPtr.Zero ? _srv2 : _whiteSrv);
            D3D.Draw(_ctx, 6);
        }
        private IntPtr _srv2;

        /// <summary>A backdrop: flat behind the screen, or — with its depth map — in 3D (far parts further back, near parts close to the screen).</summary>
        private void BackQuad(LibraryItem it, float x0, float y0, float x1, float y1, float alpha, float u0, float v0, float u1, float v1)
        {
            if (it.DepthSrv == IntPtr.Zero) Quad(it.BackSrv, 0, x0, y0, x1, y1, -0.0025f, alpha, 0, u0: u0, v0: v0, u1: u1, v1: v1);
            else
            {
                float k = (u1 - u0) / Math.Max(1e-4f, x1 - x0);       // screen width -> texture u
                _srv2 = it.DepthSrv;
                Quad(it.BackSrv, 6, x0, y0, x1, y1, 0, alpha, 0, _side, 0.0015f * k * _opt.Depth, 0.0065f * k * _opt.Depth, 1, u0, v0, u1, v1);
                _srv2 = IntPtr.Zero;
            }
            DrawClip(it, x0, y0, x1, y1, alpha);                       // the playing clip over the still picture
        }

        /// <summary>
        /// 3D on: the LeiaSR weaver exists and the frame is woven; 3D off: the weaver is shut down (the runtime keeps the lens in 3D as
        /// long as a weaver exists) and one plain view is shown. Runs on the render thread.
        /// </summary>
        private void EnsureWeaver()
        {
            if (!_opt.SrWeave || _sbsSrv == IntPtr.Zero) return;
            if (!_opt.Flat && _weaver == null)
            {
                _weaver = Native.SrWeaver.Create(_ctx, _hwnd, 5.0, out _);
                if (_weaver != null) { _weaver.SetInput(_sbsSrv, (int)_outW / 2, (int)_outH, (int)D3D.DXGI_FORMAT_B8G8R8A8_UNORM); Weaver = "LeiaSR weaver"; }
                else _opt.SrWeave = false;                            // no weaver here: stay flat
            }
            else if (_opt.Flat && _weaver != null) { try { _weaver.Dispose(); } catch { } _weaver = null; }
        }

        /// <summary>The watched share as a bar along the bottom of a cover (dark track, accent fill).</summary>
        private void ProgressBar(LibraryItem it, float x0, float y0, float x1, float y1, float disp, float alpha)
        {
            if (it == null || it.Progress <= 0.005f || alpha <= 0.01f) return;
            float h = Math.Max(0.006f, (y1 - y0) * 0.022f), pad = (x1 - x0) * 0.07f, by = y1 - h - (y1 - y0) * 0.035f, w = x1 - x0 - 2 * pad;
            Quad(IntPtr.Zero, 1, x0 + pad, by, x1 - pad, by + h, disp, alpha * 0.75f, h / 2, 0.02f, 0.02f, 0.03f, 1);
            Quad(IntPtr.Zero, 1, x0 + pad, by, x0 + pad + w * Math.Clamp(it.Progress, 0.03f, 1), by + h, disp, alpha, h / 2, 0.2f, 0.62f, 1, 1);
        }

        // ---------------------------------------------------------------- frosted glass
        private IntPtr _grabTex, _grabSrv;
        private uint _grabW, _grabH;
        private int _eye; private bool _woven;

        /// <summary>Copies what is drawn so far (this eye's half included) so the glass can blur it.</summary>
        private void GrabFrame()
        {
            if (_grabW != _outW || _grabH != _outH) { D3D.Release(_grabSrv); D3D.Release(_grabTex); _grabTex = _grabSrv = IntPtr.Zero; }
            if (_grabTex == IntPtr.Zero) { _grabTex = Tex(_outW, _outH, null); _grabSrv = D3D.CreateSRV(_dev, _grabTex); _grabW = _outW; _grabH = _outH; }
            D3D.CopyResource(_ctx, _grabTex, _woven ? _sbs : _back);
        }

        /// <summary>The picture behind a rounded rectangle, blurred (frosted glass); draw a light tint over it.</summary>
        private void Glass(float x0, float y0, float x1, float y1, float radius, float alpha = 1)
        {
            if (_grabSrv == IntPtr.Zero) return;
            float eu0 = _woven ? _eye * 0.5f : 0, ew = _woven ? 0.5f : 1;   // woven: this eye's half of the side-by-side frame
            Quad(_grabSrv, 8, x0, y0, x1, y1, 0, alpha, radius, 1, 1, 1, 1, eu0 + x0 * ew, y0, eu0 + x1 * ew, y1, g0: 0.012f * ew, g1: 0.012f * _A);
        }

        private float _cursorDisp;                                   // the frontmost depth under the pointer in this frame

        private void Render()
        {
            EnsureWeaver();
            _cursorDisp = 0;
            bool woven = _weaver != null;
            var rtv = woven ? _sbsRtv : _backRtv;
            if (_opt.World == LibraryWorld.Classic) D3D.ClearRTV(_ctx, rtv, 0.02f, 0.025f, 0.035f); else D3D.ClearRTV(_ctx, rtv, 0, 0, 0);
            D3D.OMSetRT(_ctx, rtv);
            D3D.OMSetBlendState(_ctx, _blend);
            D3D.IASetInputLayout(_ctx, IntPtr.Zero); D3D.IASetTopology(_ctx, 4);
            D3D.VSSetShader(_ctx, _vs); D3D.PSSetShader(_ctx, _ps); D3D.PSSetSampler(_ctx, _sampler);
            D3D.VSSetCB(_ctx, _cb); D3D.PSSetCB(_ctx, _cb);
            _A = Aspect();
            _hits.Clear();
            int eyes = woven ? 2 : 1;
            for (int e = 0; e < eyes; e++)
            {
                _side = woven ? (_opt.Flat ? 0 : e == 0 ? 1 : -1) : _opt.PreviewEye;   // flat: both eyes see the centre view
                _eye = e; _woven = woven;
                float vw = woven ? _outW / 2f : _outW;
                D3D.RSSetViewport(_ctx, new D3D.VIEWPORT { X = woven ? e * vw : 0, W = vw, H = _outH, MaxZ = 1 });
                if (_opt.World >= LibraryWorld.Moon)
                {
                    // the world, rendered for this eye with its own camera, then the tiles on top (UI pipeline again)
                    _worldR.Draw(_ctx, _opt.World, _side * _opt.Depth, (float)_clock.Elapsed.TotalSeconds, vw / _outH, _headX, _headY);
                    D3D.OMSetBlendState(_ctx, _blend);
                    D3D.IASetInputLayout(_ctx, IntPtr.Zero); D3D.IASetTopology(_ctx, 4);
                    D3D.VSSetShader(_ctx, _vs); D3D.PSSetShader(_ctx, _ps); D3D.PSSetSampler(_ctx, _sampler);
                    D3D.VSSetCB(_ctx, _cb); D3D.PSSetCB(_ctx, _cb);
                }
                DrawScene(e == 0);
            }
            D3D.PSSetSRVs(_ctx, IntPtr.Zero);
            D3D.OMSetBlendState(_ctx, IntPtr.Zero);
            var snap = Interlocked.Exchange(ref _snapshot, null); if (snap != null) SaveSnapshot(woven ? _sbs : _back, snap);
            if (woven) { D3D.RSSetViewport(_ctx, new D3D.VIEWPORT { W = _outW, H = _outH, MaxZ = 1 }); D3D.OMSetRT(_ctx, _backRtv); _weaver.Weave(); }
        }

        private void DrawScene(bool collectHits)
        {
            if (PageOpen)
            {
                ShowBack(_heroItem, 1);                                // the focused title's art stays behind the page
                DrawPage();
                DrawOverlay();
                return;
            }
            if (_opt.Style == LibraryStyle.Tiles) DrawTiles(collectHits);
            else if (_opt.Style == LibraryStyle.Xmb) DrawXmb(collectHits);
            else if (_opt.Style == LibraryStyle.Coverflow) DrawCoverflow(collectHits);
            else if (_opt.Style == LibraryStyle.Showcase) DrawShowcase(collectHits);
            else DrawRows(collectHits);
            DrawOverlay();
        }

        private void DrawRows(bool collectHits)
        {
            float A = _A;
            // hero: backdrop behind the screen (−0.25 %), cropped to fill the top
            const float heroB = 0.72f;
            void Back(LibraryItem it, float alpha)
            {
                if (it == null || it.BackSrv == IntPtr.Zero || alpha <= 0) return;
                float ia = it.BackW / (float)Math.Max(1, it.BackH), ra = A / heroB;
                float u0 = 0, u1 = 1, v0 = 0, v1 = 1;
                if (ia > ra) { float w = ra / ia; u0 = 0.5f - w / 2 + 0.08f * w; u1 = u0 + w; if (u1 > 1) { u0 -= u1 - 1; u1 = 1; } } else { float h = ia / ra; v0 = 0; v1 = h; }
                BackQuad(it, -0.01f, 0, 1.01f, heroB, alpha, u0, v0, u1, v1);
            }
            bool world = _opt.World >= LibraryWorld.Moon;
            float backA = world ? 0.45f : 1, shadeA = world ? 0.55f : 1;   // over a 3D world the film backdrop is translucent
            Back(_heroPrev, PrevBackAlpha * backA);
            Back(_heroItem, _heroFade * backA);
            // shading: left for the text, bottom into the rows
            Quad(IntPtr.Zero, 3, -0.01f, 0, 0.75f, heroB, -0.0025f, shadeA, 0, 0.02f, 0.025f, 0.035f, 0.92f, g0: 0, g1: 0.0f, g2: 1f);
            if (!world) Quad(IntPtr.Zero, 3, -0.01f, heroB * 0.45f, 1.01f, heroB + 0.002f, -0.0025f, 1, 0, 0.02f, 0.025f, 0.035f, 1f, g0: 1, g1: 0f, g2: 1f);
            // title, meta, summary (screen plane)
            float tw = 0.5f, th = tw * A * HeroH / HeroW;
            HeroText(Margin, Math.Max(0.12f + TopInset, RowsTop - 0.02f - th * 340f / HeroH), tw, 1);   // above the first row: logo, meta line, about two lines of summary
            // rows: the active one full size, the others smaller (about half of the next row's covers shows below); smooth while moving
            float gap = 0.014f, lhFull = 0.034f;
            int nr = _opt.Rows.Count;
            float Act(int r) => 1 - Math.Min(1, Math.Abs(r - _scrollRow));
            float Scale(int r) => SmallRow + (1 - SmallRow) * Act(r);
            float RowH(int r) => lhFull * (0.8f + 0.2f * Act(r)) + 0.024f + PosterH * Scale(r) + 0.035f;
            var tops = new float[nr + 1];
            for (int r = 0; r < nr; r++) tops[r + 1] = tops[r] + RowH(r);
            int fr0 = Math.Clamp((int)Math.Floor(_scrollRow), 0, Math.Max(0, nr - 1));
            float frac = Math.Clamp(_scrollRow - fr0, 0, 1);
            float focusTop = tops[fr0] + (fr0 + 1 <= nr ? (tops[Math.Min(nr, fr0 + 1)] - tops[fr0]) * frac : 0);
            for (int r = 0; r < nr; r++)
            {
                float y = RowsTop + tops[r] - focusTop, sc0 = Scale(r);
                if (y > 1.02f || y + RowH(r) < RowsTop - 0.2f) continue;
                float rowAlpha = Math.Clamp(1 - (RowsTop - y) / 0.15f, 0, 1);   // rows above the active one fade out
                float lh = lhFull * (0.8f + 0.2f * Act(r)), lw = lh * (1024f / LabelH) / A;
                float lv0 = r * LabelH / (float)(LabelH * (nr + 1)), lv1 = (r + 1) * LabelH / (float)(LabelH * (nr + 1));
                Quad(_labelsSrv, 2, Margin, y, Margin + lw, y + lh, 0, rowAlpha * (r == _fr ? 1 : 0.65f), 0, 1, 1, 1, 1, 0, lv0, 1, lv1);
                var items = _opt.Rows[r].Items;
                float sx = _scrollX.TryGetValue(r, out var s) ? s : 0;
                float ph = PosterH * sc0, pw = ph * (2f / 3f) / A, py = y + lh + 0.024f;   // room between the row name and its covers
                for (int i = 0; i < items.Count; i++)
                {
                    float x0 = Margin + (i - sx) * (pw + gap);
                    if (x0 > 1.05f || x0 + pw < -0.05f) continue;
                    bool focus = r == _fr && i == _fi;
                    float k = focus ? _focusAnim : 0;
                    float sc = 1 + 0.12f * k, cx = x0 + pw / 2, cy = py + ph / 2;
                    float hw = pw / 2 * sc, hh = ph / 2 * sc, disp = 0.003f * k;
                    Quad(items[i].PosterSrv, 0, cx - hw, cy - hh, cx + hw, cy + hh, disp, rowAlpha * (focus ? 1 : r == _fr ? 0.82f : 0.7f), 0.012f);
                    ProgressBar(items[i], cx - hw, cy - hh, cx + hw, cy + hh, disp, rowAlpha);
                    if (focus) Quad(IntPtr.Zero, 4, cx - hw, cy - hh, cx + hw, cy + hh, disp, rowAlpha * k, 0.012f, 1, 1, 1, 0.95f, g1: 0.004f);
                    if (collectHits) _hits.Add((items[i], r, i, x0, py, x0 + pw, py + ph));
                }
            }
        }

        /// <summary>A key pressed in the view (arrows, Enter, Esc, Tab, the letter keys).</summary>
        private void KeyDown(int key)
        {
            _padMode = false; _inputSeen = true;
            if (MenuKey(key)) return;
            if (PageKey(key)) return;
            switch (key)
            {
                case 0x25: Nav(0, -1); break; case 0x27: Nav(0, 1); break;
                case 0x26: Nav(-1, 0); break; case 0x28: Nav(1, 0); break;
                case 0x21: Page(-1); break; case 0x22: Page(1); break; case 0x09: SwitchSection(GetKeyState(0x10) < 0 ? -1 : 1); break;   // Tab / Shift+Tab: next / previous section
                case 0x53: NextStyle(); break;   // S: next layout
                case 0x70: ToggleHints(); break;   // F1: the shortcuts on / off
                case 0x0D: case 0x20: Play(); break;
                case 0x1B: case 0x08: if (!Embedded) _stop = true; break;
                case 0x7B: _snapshot = StereoConverter.PlayerSnapshotPath().Replace("player-", "library-"); break;
                case 0x57: NextWorld(); break;   // W: next background world
                case 0x49: case 0x5D: OpenItemPage(); break;   // I / the context menu key: the title's page
                case 0x44: Toggle3D(); break;    // D: 3D on / off
                case 0x24: _fi = 0; break; case 0x23: _fi = int.MaxValue; ClampFocus(); break;
            }
        }

        // ---------------------------------------------------------------- navigation sounds (controller and keyboard)
        /// <summary>Where the focus is (rows, menu, page, section): a move that leaves it unchanged hit the end.</summary>
        private string FocusSig() => $"{_fr}|{_fi}|{_menuOpen}|{_menuSel}|{_menuSettings}|{PageOpen}|{_pageRow}|{_pageSub}|{_opt.Section}";

        private static void KeySound(int key, bool moved)
        {
            switch (key)
            {
                case 0x25: case 0x26: case 0x27: case 0x28: case 0x21: case 0x22: case 0x24: case 0x23:
                    UiSounds.Play(moved ? UiSounds.Kind.Move : UiSounds.Kind.Bump); break;
                case 0x0D: case 0x20: case 0x49: case 0x5D: case 0x53: case 0x57: UiSounds.Play(UiSounds.Kind.Select); break;
                case 0x1B: case 0x08: UiSounds.Play(UiSounds.Kind.Back); break;
                case 0x09: UiSounds.Play(UiSounds.Kind.Section); break;
                case 0x4D: UiSounds.Play(UiSounds.Kind.Menu); break;
                case 0x44: UiSounds.Play(UiSounds.Kind.Toggle3D); break;
            }
        }

        private static void PadSound(Gamepad.Action a, bool moved)
        {
            switch (a)
            {
                case Gamepad.Action.Up: case Gamepad.Action.Down: case Gamepad.Action.Left: case Gamepad.Action.Right:
                case Gamepad.Action.PageLeft: case Gamepad.Action.PageRight:
                    UiSounds.Play(moved ? UiSounds.Kind.Move : UiSounds.Kind.Bump); break;
                case Gamepad.Action.Accept: case Gamepad.Action.Menu: case Gamepad.Action.Style: UiSounds.Play(UiSounds.Kind.Select); break;
                case Gamepad.Action.Back: UiSounds.Play(UiSounds.Kind.Back); break;
                case Gamepad.Action.PrevSection: case Gamepad.Action.NextSection: UiSounds.Play(UiSounds.Kind.Section); break;
                case Gamepad.Action.OpenMenu: UiSounds.Play(UiSounds.Kind.Menu); break;
                case Gamepad.Action.Toggle3D: UiSounds.Play(UiSounds.Kind.Toggle3D); break;
            }
        }

        /// <summary>Hint (top right) and the 3D cursor: the same in every layout.</summary>
        private void DrawOverlay()
        {
            float A = _A;
            GrabFrame();                                                // the picture so far, for the frosted glass behind the top controls
            {
                float lh = 0.028f, lw = lh * (1024f / LabelH) / A; int n = _opt.Rows.Count;
                if (_hintSrv != IntPtr.Zero) DrawHint();
                else Quad(_labelsSrv, 2, 1 - Margin - lw, 0.04f, 1 - Margin, 0.04f + lh, 0, 0.6f, 0, 1, 1, 1, 1, 0, n * LabelH / (float)(LabelH * (n + 1)), 1, 1);
                DrawButtonGlass();
                DrawTopBar();
                DrawMenu();
                DrawWindowBar();
                DrawStatus();
            }
            // 3D cursor (woven), just in front of the screen while the mouse moves
            if (!Embedded && _inside && _clock.Elapsed.TotalSeconds - _lastMouseMove < 3)   // the Windows pointer is hidden over the view: ours, in 2D and 3D
            {
                float u = _mouseX / (float)_outW, v = _mouseY / (float)_outH, s = 0.03f;
                if (_cursorHand) { u -= 0.36f * s / A; v -= 0.03f * s; }   // the hand: fingertip on the pointer
                Quad(IntPtr.Zero, _cursorHand ? 9 : 5, u, v, u + s / A, v + s, Math.Max(0.002f, _cursorDisp + 0.0015f), 1);
            }
        }

        private void Cleanup()
        {
            try { _weaver?.Dispose(); } catch { }
            try { _worldR?.Dispose(); } catch { }
            _weaver = null;
            foreach (var row in _opt.Rows) foreach (var it in row.Items) { D3D.Release(it.PosterSrv); it.PosterSrv = IntPtr.Zero; D3D.Release(it.BackSrv); it.BackSrv = IntPtr.Zero; D3D.Release(it.DepthSrv); it.DepthSrv = IntPtr.Zero; it.BackState = 0; D3D.Release(it.LogoSrv); it.LogoSrv = IntPtr.Zero; it.LogoState = 0; }
            ReleaseShowcase();
            StopClip();
            ReleaseTextCache();
            D3D.Release(_grabSrv); D3D.Release(_grabTex); _grabSrv = _grabTex = IntPtr.Zero;
            ReleaseHint(); D3D.Release(_toggleSrv); _toggleSrv = IntPtr.Zero; ReleaseMenu(); ReleaseImages();
            foreach (var p in new[] { _sbsSrv, _sbsRtv, _sbs, _heroSrv, _heroText, _labelsSrv, _labels, _whiteSrv, _blend, _sampler, _cb, _ps, _vs, _backRtv, _back, _swap, _ctx, _dev, _adapter, _factory }) D3D.Release(p);
            if (_hwnd != IntPtr.Zero && IsWindow(_hwnd)) DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }

    /// <summary>GDI text into BGRA bitmaps (grayscale antialiasing: white text on a background colour = coverage in every channel).</summary>
    internal static unsafe class Gdi
    {
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] private static extern bool GdiFlush();
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bi, uint usage, out IntPtr bits, IntPtr sec, uint off);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateFontW(int h, int w, int esc, int orient, int weight, uint italic, uint underline, uint strike, uint charset, uint outPrec, uint clipPrec, uint quality, uint pitch, string face);
        [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr dc, uint c);
        [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr dc, int m);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(IntPtr dc, string s, int n, ref D3D.RECT r, uint f);
        [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern int AddFontResourceExW(string path, uint fl, IntPtr res);

        /// <summary>OdySee's own type (OFL, Assets/Fonts): Outfit for titles and labels, Manrope for text; only for this process (FR_PRIVATE).</summary>
        public static readonly bool OwnFonts = LoadOwnFonts();
        private static bool LoadOwnFonts()
        {
            try
            {
                string dir = System.IO.Path.Combine(AppContext.BaseDirectory, "fonts");
                int n = 0;
                foreach (var f in new[] { "Outfit.ttf", "Manrope.ttf" }) { string p = System.IO.Path.Combine(dir, f); if (System.IO.File.Exists(p) && AddFontResourceExW(p, 0x10 /* FR_PRIVATE */, IntPtr.Zero) > 0) n++; }
                return n == 2;
            }
            catch { return false; }
        }

        private static readonly string[] Weights = { "Thin", "ExtraLight", "Light", "Regular", "Medium", "SemiBold", "Bold", "ExtraBold", "Black" };

        /// <summary>
        /// GDI picks only Regular and Bold of a variable font by weight; the other weights are reached by the named instance
        /// ("Outfit SemiBold"), at weight 400 so GDI does not embolden them on top.
        /// </summary>
        private static string Instance(string face, ref int weight)
        {
            if (!OwnFonts || face is not ("Outfit" or "Manrope")) return face;
            int k = Math.Clamp((weight + 50) / 100 - 1, 0, 8);
            if (face == "Manrope") k = Math.Clamp(k, 1, 7);            // Manrope: ExtraLight .. ExtraBold
            weight = 400;
            return face + " " + Weights[k];
        }

        public static IntPtr Font(int px, int weight, string face, uint quality = 5 /* CLEARTYPE_NATURAL */) { face = Available(Instance(face, ref weight)); return CreateFontW(-px, 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, quality, 0, face); }

        /// <summary>
        /// Windows 11 faces have a Windows 10 counterpart: without it GDI silently picks another font, and the icons come out as
        /// empty squares (a tester on Windows 10: "buttons have no icon").
        /// </summary>
        private static string Available(string face) => face switch
        {
            "Segoe Fluent Icons" => Installed("Segoe Fluent Icons") ? face : "Segoe MDL2 Assets",
            "Segoe UI Variable Text" or "Segoe UI Variable Display" => Installed("Segoe UI Variable") ? face : "Segoe UI",
            _ => face,
        };

        private static readonly Dictionary<string, bool> s_installed = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>A font family whose name starts with <paramref name="family"/> is installed (machine or user fonts).</summary>
        private static bool Installed(string family)
        {
            lock (s_installed)
            {
                if (s_installed.TryGetValue(family, out bool known)) return known;
                bool found = false;
                foreach (var hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
                {
                    try
                    {
                        using var k = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
                        if (k != null && k.GetValueNames().Any(n => n.StartsWith(family, StringComparison.OrdinalIgnoreCase))) { found = true; break; }
                    }
                    catch { }
                }
                return s_installed[family] = found;
            }
        }
        [DllImport("gdi32.dll")] private static extern int SetTextCharacterExtra(IntPtr dc, int extra);
        /// <summary>Letter spacing in pixels (0 = normal).</summary>
        public static void Tracking(IntPtr dc, int px) => SetTextCharacterExtra(dc, px);
        // the library's type: large display titles, DIN-style labels in capitals, readable body text
        public static string Display => OwnFonts ? "Outfit" : "Segoe UI Variable Display";
        public static string Label => OwnFonts ? "Outfit" : "Bahnschrift";
        public static string Body => OwnFonts ? "Manrope" : "Segoe UI Variable Text";
        public static void Select(IntPtr dc, IntPtr f) => SelectObject(dc, f);
        /// <summary>Width of a single line in the selected font (pixels).</summary>
        public static int Measure(IntPtr dc, string s) { var r = new D3D.RECT { Right = 10000, Bottom = 1000 }; DrawTextW(dc, s ?? "", -1, ref r, 0x400 | 0x20 | 0x800); return r.Right - r.Left; }
        public static void Delete(IntPtr f) => DeleteObject(f);
        public static void Text(IntPtr dc, string s, int x, int y, int w, int h, uint flags) { var r = new D3D.RECT { Left = x, Top = y, Right = x + w, Bottom = y + h }; DrawTextW(dc, s ?? "", -1, ref r, flags | 0x800); }
        [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint c);
        [DllImport("gdi32.dll")] private static extern IntPtr CreatePen(int style, int width, uint c);
        [DllImport("gdi32.dll")] private static extern bool RoundRect(IntPtr dc, int l, int t, int r, int b, int w, int h);
        /// <summary>A pill (fully rounded rectangle) in coverage gray: <paramref name="fill"/> / <paramref name="border"/> are 0xRRGGBB (brighter = more opaque).</summary>
        public static void Pill(IntPtr dc, int x, int y, int w, int h, uint fill, uint border)
        {
            IntPtr br = CreateSolidBrush(fill), pen = CreatePen(0, 2, border);
            IntPtr ob = SelectObject(dc, br), op = SelectObject(dc, pen);
            RoundRect(dc, x, y, x + w, y + h, h, h);
            SelectObject(dc, ob); SelectObject(dc, op); DeleteObject(br); DeleteObject(pen);
        }

        /// <summary>Renders into a w×h BGRA buffer; <paramref name="bg"/> = 0xRRGGBB background (0 = black, for coverage text).</summary>
        public static byte[] Render(int w, int h, Action<IntPtr> draw, uint bg = 0)
        {
            var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero), bmp = CreateDIBSection(dc, ref bi, 0, out var bits, IntPtr.Zero, 0);
            var old = SelectObject(dc, bmp);
            uint* px = (uint*)bits; uint c = 0xFF000000 | bg;
            for (int i = 0; i < w * h; i++) px[i] = c;
            SetBkMode(dc, 1); SetTextColor(dc, 0xFFFFFF);
            draw(dc);
            GdiFlush();
            var result = new byte[w * h * 4];
            Marshal.Copy(bits, result, 0, result.Length);
            for (int i = 3; i < result.Length; i += 4) result[i] = 255;
            SelectObject(dc, old); DeleteObject(bmp); DeleteDC(dc);
            return result;
        }
    }
}
