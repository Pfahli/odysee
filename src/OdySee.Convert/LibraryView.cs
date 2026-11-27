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
        public object Tag;
        internal IntPtr PosterSrv, BackSrv; internal int BackW, BackH; internal volatile int BackState; internal (byte[] bgra, int w, int h)? BackData; internal double BackUsed;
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
    }

    /// <summary>
    /// Full-screen media library in the style of a TV app, rendered for both eyes: the backdrop of the selected title sits slightly
    /// behind the screen, title and summary on the screen plane, poster rows below; the selected poster grows and comes forward.
    /// Arrow keys / mouse / wheel to move, Enter or click to play, Esc to leave. Raw D3D11, the same weaver as the player.
    /// </summary>
    public sealed unsafe class LibraryView
    {
        public event Action<LibraryItem> PlayRequested;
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
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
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
        private uint _outW, _outH;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastT;
        private float _scrollRow, _focusAnim;
        private readonly Dictionary<int, float> _scrollX = new();
        private LibraryItem _heroItem, _heroPrev; private float _heroFade = 1;
        private int _heroFor = -1;
        private int _mouseX = -1, _mouseY = -1; private bool _inside; private double _lastMouseMove, _edgeNext;
        private readonly List<(LibraryItem item, int row, int idx, float x0, float y0, float x1, float y1)> _hits = new();
        private const int HeroW = 1600, HeroH = 640, LabelH = 64;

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
                SetThreadDpiAwarenessContext((IntPtr)(-4));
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
            var r = MonitorRect();
            _hwnd = CreateWindowExW(0, "OdySeeLibrary3D", "OdySee " + _opt.Title, 0x80000000 | 0x10000000, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx failed");
            SetForegroundWindow(_hwnd);
            GetClientRect(_hwnd, out var cr);
            _outW = (uint)Math.Max(1, cr.Right - cr.Left); _outH = (uint)Math.Max(1, cr.Bottom - cr.Top);
            D3D.Check(D3D.QI(_factory, D3D.IID_IDXGIFactory2, out var f2), "IDXGIFactory2");
            var sd = new D3D.SWAP_CHAIN_DESC1 { Width = _outW, Height = _outH, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, BufferUsage = 0x20, BufferCount = 2, SwapEffect = 4 };
            _swap = D3D.CreateSwapChainForHwnd(f2, _dev, _hwnd, sd); D3D.Release(f2);
            _back = D3D.GetBuffer(_swap); _backRtv = D3D.CreateRTV(_dev, _back);
            if (_opt.SrWeave)
            {
                _weaver = Native.SrWeaver.Create(_ctx, _hwnd, 5.0, out var err);
                if (_weaver != null)
                {
                    _sbs = Tex(_outW, _outH, null, true); _sbsRtv = D3D.CreateRTV(_dev, _sbs); _sbsSrv = D3D.CreateSRV(_dev, _sbs);
                    _weaver.SetInput(_sbsSrv, (int)_outW / 2, (int)_outH, (int)D3D.DXGI_FORMAT_B8G8R8A8_UNORM);
                    Weaver = "LeiaSR weaver";
                }
                else Weaver = "not weaving: " + err;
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
SamplerState Lin : register(s0);
cbuffer Q : register(b0)
{
    float4 Rect;   // x0, y0, x1, y1 in the eye viewport (0..1)
    float4 UV;     // texture rectangle
    float4 P0;     // kind, alpha, corner radius (eye heights), eye aspect
    float4 Col;    // colour (solid, text, ring, gradient)
    float4 P1;     // gradient: direction, from, to; ring width; P1.w = pixel size (eye heights)
};
struct V { float4 pos : SV_Position; float2 uv : TEXCOORD0; float2 lp : TEXCOORD1; };
V VS(uint id : SV_VertexID)
{
    float2 c[6] = { float2(0, 0), float2(1, 0), float2(0, 1), float2(0, 1), float2(1, 0), float2(1, 1) };
    float2 t = c[id]; float2 e = lerp(Rect.xy, Rect.zw, t);
    V o; o.pos = float4(e.x * 2 - 1, 1 - e.y * 2, 0, 1); o.uv = lerp(UV.xy, UV.zw, t); o.lp = t; return o;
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
    if (kind == 0) { float3 c = Tex.SampleLevel(Lin, i.uv, 0).rgb; return float4(c, 1) * cov * a; }
    if (kind == 1) return float4(Col.rgb, 1) * Col.a * cov * a;
    if (kind == 2) { float t = Tex.SampleLevel(Lin, i.uv, 0).g; return float4(Col.rgb, 1) * t * Col.a * a; }
    if (kind == 3) { float t = P1.x > 0.5 ? i.lp.y : 1 - i.lp.x; float g = smoothstep(P1.y, P1.z, t); return float4(Col.rgb, 1) * g * Col.a * a; }
    if (kind == 4) { float r = saturate(0.5 - (abs(d + P1.y * 0.5) - P1.y * 0.5) / aa); return float4(Col.rgb, 1) * r * Col.a * a; }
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
            _cb = D3D.CreateBuffer(_dev, new D3D.BUFFER_DESC { ByteWidth = 80, Usage = D3D.D3D11_USAGE_DYNAMIC, BindFlags = D3D.BIND_CONSTANT_BUFFER, CPUAccessFlags = D3D.CPU_ACCESS_WRITE });
            _sampler = D3D.CreateSampler(_dev, new D3D.SAMPLER_DESC { Filter = 0x15, AddressU = 3, AddressV = 3, AddressW = 3, MaxLOD = float.MaxValue });
            _blend = D3D.CreatePremultipliedBlend(_dev);
            _whiteSrv = Srv(1, 1, new byte[] { 255, 255, 255, 255 }, out _);
            _heroText = Tex(HeroW, HeroH, null); _heroSrv = D3D.CreateSRV(_dev, _heroText);
            // row labels (one strip per row) and the hint, drawn once
            int rows = Math.Max(1, _opt.Rows.Count);
            var lbl = Gdi.Render(1024, LabelH * (rows + 1), dc =>
            {
                var f = Gdi.Font(46, 700, "Segoe UI"); Gdi.Select(dc, f);
                for (int r = 0; r < _opt.Rows.Count; r++) Gdi.Text(dc, _opt.Rows[r].Name, 4, r * LabelH, 1020, LabelH, 0x24 | 0x8000);
                var g = Gdi.Font(34, 600, "Segoe UI"); Gdi.Select(dc, g);
                Gdi.Text(dc, "Enter: play   ·   Esc: back", 4, rows * LabelH, 1016, LabelH, 0x24 | 0x2);
                Gdi.Delete(f); Gdi.Delete(g);
            });
            _labels = Tex(1024, (uint)(LabelH * (rows + 1)), lbl); _labelsSrv = D3D.CreateSRV(_dev, _labels);
            // posters (title tiles for items without a poster)
            foreach (var row in _opt.Rows)
                foreach (var it in row.Items)
                {
                    if (it.PosterSrv != IntPtr.Zero) continue;
                    if (it.Poster != null && it.PosterW > 0) it.PosterSrv = Srv((uint)it.PosterW, (uint)it.PosterH, it.Poster, out _);
                    else
                    {
                        var tile = Gdi.Render(256, 384, dc =>
                        {
                            var f = Gdi.Font(34, 700, "Segoe UI"); Gdi.Select(dc, f);
                            Gdi.Text(dc, it.Title ?? "", 16, 16, 224, 352, 0x1 | 0x10 | 0x4000); // CENTER | WORDBREAK | WORD_ELLIPSIS
                            Gdi.Delete(f);
                        }, 0x30251C);
                        it.PosterSrv = Srv(256, 384, tile, out _);
                    }
                }
        }

        // ---------------------------------------------------------------- loop
        private void Loop()
        {
            while (!_stop)
            {
                while (PeekMessageW(out var m, IntPtr.Zero, 0, 0, 1))
                {
                    if (m.hwnd == _hwnd) OnMessage(m.message, m.wParam, m.lParam);
                    TranslateMessage(ref m); DispatchMessageW(ref m);
                }
                if (!IsWindow(_hwnd)) break;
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
                    switch ((int)wp)
                    {
                        case 0x25: Move(0, -1); break; case 0x27: Move(0, 1); break;
                        case 0x26: Move(-1, 0); break; case 0x28: Move(1, 0); break;
                        case 0x0D: case 0x20: Play(); break;
                        case 0x1B: case 0x08: _stop = true; break;
                        case 0x7B: _snapshot = StereoConverter.PlayerSnapshotPath().Replace("player-", "library-"); break;
                        case 0x24: _fi = 0; break; case 0x23: _fi = int.MaxValue; ClampFocus(); break;
                    }
                    break;
                case 0x200: // mouse move: focus follows the pointer
                {
                    long l = lp.ToInt64(); _mouseX = (short)(l & 0xFFFF); _mouseY = (short)((l >> 16) & 0xFFFF); _lastMouseMove = _clock.Elapsed.TotalSeconds;
                    var h = Hit(_mouseX, _mouseY); if (h != null) { _fr = h.Value.row; _fi = h.Value.idx; }
                    break;
                }
                case 0x201: { long l = lp.ToInt64(); var h = Hit((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF)); if (h != null) { _fr = h.Value.row; _fi = h.Value.idx; Play(); } break; }
                case 0x20A: { int delta = (short)((wp.ToInt64() >> 16) & 0xFFFF); bool shift = (wp.ToInt64() & 0x4) != 0; if (shift) Move(0, delta > 0 ? -1 : 1); else Move(delta > 0 ? -1 : 1, 0); break; }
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

        private void Play() { var it = Focused; if (it != null) try { PlayRequested?.Invoke(it); } catch { } }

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
            }
            if (f != null && f.BackState == 1 && f.BackData != null) { var bd = f.BackData.Value; f.BackSrv = Srv((uint)bd.w, (uint)bd.h, bd.bgra, out _); f.BackW = bd.w; f.BackH = bd.h; f.BackData = null; f.BackState = 2; TrimBackdrops(); }
            if (f != null) f.BackUsed = t;
            _heroFade = Math.Min(1, _heroFade + dt * 3);
            _focusAnim = Approach(_focusAnim, 1, 12, dt);
            // pointer (3D cursor when woven)
            GetCursorPos(out var sp); var cp = sp; ScreenToClient(_hwnd, ref cp);
            _inside = cp.X >= 0 && cp.Y >= 0 && cp.X < _outW && cp.Y < _outH && WindowFromPoint(sp) == _hwnd;
            if (_inside) { _mouseX = cp.X; _mouseY = cp.Y; SetCursor(IntPtr.Zero); }
            // edges: resting the pointer at the left / right edge of the rows, or above them, moves on (hand pointer, no wheel)
            if (_inside && t >= _edgeNext)
            {
                float u = cp.X / (float)_outW, v = cp.Y / (float)_outH;
                int di = v > RowsTop - 0.02f ? (u < 0.03f ? -1 : u > 0.97f ? 1 : 0) : 0;
                int dr = v > 0.5f && v < RowsTop - 0.03f && u > 0.1f && u < 0.9f ? -1 : 0;
                if (di != 0 || dr != 0) { Move(dr, di); _edgeNext = t + (dr != 0 ? 0.7 : 0.3); }
            }
        }

        private void RequestBackdrop(LibraryItem it)
        {
            if (it.BackState != 0 || it.LoadBackdrop == null) return;
            it.BackState = -1;
            Task.Run(() => { try { var d = it.LoadBackdrop(); if (d != null) { it.BackData = d; it.BackState = 1; } else it.BackState = 3; } catch { it.BackState = 3; } });
        }

        private void TrimBackdrops()
        {
            var loaded = _opt.Rows.SelectMany(r => r.Items).Distinct().Where(i => i.BackSrv != IntPtr.Zero).OrderByDescending(i => i.BackUsed).ToList();
            foreach (var i in loaded.Skip(16)) { if (i == _heroItem || i == _heroPrev) continue; D3D.Release(i.BackSrv); i.BackSrv = IntPtr.Zero; i.BackState = 0; }
        }

        private void RenderHeroText(LibraryItem it)
        {
            var px = Gdi.Render(HeroW, HeroH, dc =>
            {
                var title = Gdi.Font(104, 800, "Segoe UI"); var meta = Gdi.Font(42, 600, "Segoe UI"); var body = Gdi.Font(40, 400, "Segoe UI");
                Gdi.Select(dc, title); Gdi.Text(dc, it.Title ?? "", 0, 0, HeroW, 150, 0x24 | 0x8000);
                Gdi.Select(dc, meta); Gdi.Text(dc, it.Meta ?? "", 0, 160, HeroW, 64, 0x24 | 0x8000);
                Gdi.Select(dc, body); Gdi.Text(dc, it.Overview ?? "", 0, 240, (int)(HeroW * 0.92), HeroH - 250, 0x10 | 0x4000 | 0x2000);
                Gdi.Delete(title); Gdi.Delete(meta); Gdi.Delete(body);
            });
            fixed (byte* p = px) D3D.UpdateSubresource(_ctx, _heroText, p, HeroW * 4);
        }

        // ---------------------------------------------------------------- drawing
        private const float PosterH = 0.25f, Margin = 0.045f, RowsTop = 0.635f, RowPitch = 0.33f;
        private float Aspect() => _outW / (float)Math.Max(1, _outH); // one eye as the viewer sees it (half-SBS stretched / single view)
        private float _side, _A;

        private void Quad(IntPtr srv, int kind, float x0, float y0, float x1, float y1, float disp, float alpha, float radius = 0, float r = 1, float g = 1, float b = 1, float ca = 1,
                          float u0 = 0, float v0 = 0, float u1 = 1, float v1 = 1, float g0 = 0, float g1 = 0, float g2 = 1)
        {
            if (alpha <= 0.003f || x1 < -0.1f || x0 > 1.1f || y1 < 0 || y0 > 1) return;
            float sh = _side * disp;
            if (D3D.Map(_ctx, _cb, D3D.MAP_WRITE_DISCARD, 0, out var m) < 0) return;
            float* p = (float*)m.pData;
            p[0] = x0 + sh; p[1] = y0; p[2] = x1 + sh; p[3] = y1;
            p[4] = u0; p[5] = v0; p[6] = u1; p[7] = v1;
            p[8] = kind; p[9] = alpha; p[10] = radius; p[11] = _A;
            p[12] = r; p[13] = g; p[14] = b; p[15] = ca;
            p[16] = g0; p[17] = g1; p[18] = g2; p[19] = 1f / _outH;
            D3D.Unmap(_ctx, _cb);
            D3D.PSSetSRVs(_ctx, srv == IntPtr.Zero ? _whiteSrv : srv);
            D3D.Draw(_ctx, 6);
        }

        private void Render()
        {
            bool woven = _weaver != null;
            var rtv = woven ? _sbsRtv : _backRtv;
            D3D.ClearRTV(_ctx, rtv, 0.02f, 0.025f, 0.035f);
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
                _side = woven ? (e == 0 ? 1 : -1) : 0;
                float vw = woven ? _outW / 2f : _outW;
                D3D.RSSetViewport(_ctx, new D3D.VIEWPORT { X = woven ? e * vw : 0, W = vw, H = _outH, MaxZ = 1 });
                DrawScene(e == 0);
            }
            D3D.PSSetSRVs(_ctx, IntPtr.Zero);
            D3D.OMSetBlendState(_ctx, IntPtr.Zero);
            var snap = Interlocked.Exchange(ref _snapshot, null); if (snap != null) SaveSnapshot(woven ? _sbs : _back, snap);
            if (woven) { D3D.RSSetViewport(_ctx, new D3D.VIEWPORT { W = _outW, H = _outH, MaxZ = 1 }); D3D.OMSetRT(_ctx, _backRtv); _weaver.Weave(); }
        }

        private void DrawScene(bool collectHits)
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
                Quad(it.BackSrv, 0, -0.01f, 0, 1.01f, heroB, -0.0025f, alpha, 0, u0: u0, v0: v0, u1: u1, v1: v1);
            }
            Back(_heroPrev, 1);
            Back(_heroItem, _heroFade);
            // shading: left for the text, bottom into the rows
            Quad(IntPtr.Zero, 3, -0.01f, 0, 0.75f, heroB, -0.0025f, 1, 0, 0.02f, 0.025f, 0.035f, 0.92f, g0: 0, g1: 0.0f, g2: 1f);
            Quad(IntPtr.Zero, 3, -0.01f, heroB * 0.45f, 1.01f, heroB + 0.002f, -0.0025f, 1, 0, 0.02f, 0.025f, 0.035f, 1f, g0: 1, g1: 0f, g2: 1f);
            // title, meta, summary (screen plane)
            float tw = 0.5f, th = tw * A * HeroH / HeroW;
            Quad(_heroSrv, 2, Margin, 0.12f, Margin + tw, 0.12f + th, 0, _heroFade, 0, 0.96f, 0.96f, 0.96f, 1);
            // rows
            float pw = PosterH * (2f / 3f) / A, gap = 0.014f;
            for (int r = 0; r < _opt.Rows.Count; r++)
            {
                float y = RowsTop + (r - _scrollRow) * RowPitch;
                if (y < RowsTop - RowPitch * 0.6f || y > 1.02f) continue;
                float rowAlpha = Math.Clamp(1 - (RowsTop - y) / (RowPitch * 0.5f), 0, 1);
                float lh = 0.034f, lw = lh * (1024f / LabelH) / A;
                float lv0 = r * LabelH / (float)(LabelH * (_opt.Rows.Count + 1)), lv1 = (r + 1) * LabelH / (float)(LabelH * (_opt.Rows.Count + 1));
                Quad(_labelsSrv, 2, Margin, y, Margin + lw, y + lh, 0, rowAlpha * (r == _fr ? 1 : 0.65f), 0, 1, 1, 1, 1, 0, lv0, 1, lv1);
                var items = _opt.Rows[r].Items;
                float sx = _scrollX.TryGetValue(r, out var s) ? s : 0;
                float py = y + lh + 0.012f;
                for (int i = 0; i < items.Count; i++)
                {
                    float x0 = Margin + (i - sx) * (pw + gap);
                    if (x0 > 1.05f || x0 + pw < -0.05f) continue;
                    bool focus = r == _fr && i == _fi;
                    float k = focus ? _focusAnim : 0;
                    float sc = 1 + 0.12f * k, cx = x0 + pw / 2, cy = py + PosterH / 2;
                    float hw = pw / 2 * sc, hh = PosterH / 2 * sc, disp = 0.003f * k;
                    Quad(items[i].PosterSrv, 0, cx - hw, cy - hh, cx + hw, cy + hh, disp, rowAlpha * (focus ? 1 : 0.82f), 0.012f);
                    if (focus) Quad(IntPtr.Zero, 4, cx - hw, cy - hh, cx + hw, cy + hh, disp, rowAlpha * k, 0.012f, 1, 1, 1, 0.95f, g1: 0.004f);
                    if (collectHits) _hits.Add((items[i], r, i, x0, py, x0 + pw, py + PosterH));
                }
            }
            // hint (top right)
            {
                float lh = 0.028f, lw = lh * (1024f / LabelH) / A; int n = _opt.Rows.Count;
                Quad(_labelsSrv, 2, 1 - Margin - lw, 0.04f, 1 - Margin, 0.04f + lh, 0, 0.6f, 0, 1, 1, 1, 1, 0, n * LabelH / (float)(LabelH * (n + 1)), 1, 1);
            }
            // 3D cursor (woven), just in front of the screen while the mouse moves
            if (_weaver != null && _inside && _clock.Elapsed.TotalSeconds - _lastMouseMove < 3)
            {
                float u = _mouseX / (float)_outW, v = _mouseY / (float)_outH, s = 0.03f;
                Quad(IntPtr.Zero, 5, u, v, u + s / A, v + s, 0.002f, 1);
            }
        }

        private void Cleanup()
        {
            try { _weaver?.Dispose(); } catch { }
            _weaver = null;
            foreach (var row in _opt.Rows) foreach (var it in row.Items) { D3D.Release(it.PosterSrv); it.PosterSrv = IntPtr.Zero; D3D.Release(it.BackSrv); it.BackSrv = IntPtr.Zero; it.BackState = 0; }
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

        public static IntPtr Font(int px, int weight, string face) => CreateFontW(-px, 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 4, 0, face);
        public static void Select(IntPtr dc, IntPtr f) => SelectObject(dc, f);
        public static void Delete(IntPtr f) => DeleteObject(f);
        public static void Text(IntPtr dc, string s, int x, int y, int w, int h, uint flags) { var r = new D3D.RECT { Left = x, Top = y, Right = x + w, Bottom = y + h }; DrawTextW(dc, s ?? "", -1, ref r, flags | 0x800); }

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
