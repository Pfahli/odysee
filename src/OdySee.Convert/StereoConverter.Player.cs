using System.Runtime.InteropServices;
using OdySee.Convert.Native;

namespace OdySee.Convert
{
    /// <summary>
    /// The 3D player window: plays in a normal window (or full screen) with its own controls drawn into both eyes with crossed
    /// disparity, so they float in front of the screen. The hovered control grows and comes closer; on the Odyssey (woven output)
    /// the Windows pointer is replaced by a 3D cursor at the controls' depth. Also detects the video's 3D format from the picture.
    /// </summary>
    public sealed unsafe partial class StereoConverter
    {
        // ================================================================ public player API
        /// <summary>The format was found from the picture (auto detection): side by side, top / bottom or 2D (depth AI).</summary>
        public event Action<StereoInput> InputDetected;
        /// <summary>The 3D button: false = the viewer switched 3D off (the hub puts the panel into 2D), true = back on.</summary>
        public event Action<bool> ThreeDChanged;
        /// <summary>Woven output with 3D switched off: the panel is in 2D, so the left view is shown full width without weaving.</summary>
        private bool Unwoven2D => _woven && _flat;
        /// <summary>The player weaves for the Odyssey (the weaver itself is shut down while 3D is off).</summary>
        private bool _woven;

        /// <summary>
        /// 3D off on the Odyssey: the LeiaSR runtime keeps the lens in 3D as long as a weaver exists, so the weaver is destroyed;
        /// 3D on creates it again. Runs on the render thread.
        /// </summary>
        private void SetWeaving(bool on)
        {
            if (!_woven) return;
            if (!on && _weaver != null)
            {
                try { _weaver.Dispose(); } catch { }
                _weaver = null;
                foreach (var x in new[] { _sbsSrv, _sbsRtv, _sbs }) D3D.Release(x);
                _sbsSrv = _sbsRtv = _sbs = IntPtr.Zero;
                Stats.Weaver = "weaver off (2D)";
            }
            else if (on && _weaver == null) { InitSrWeaver(); if (_weaver == null) _pendingToast = "3D: " + Stats.Weaver; }
        }
        /// <summary>A file was dropped onto the player window.</summary>
        public event Action<string> MediaDropped;
        public StereoInput Input => _input;
        public bool IsFullScreen => _full;
        /// <summary>2D playback: both eyes get the same (left) view.</summary>
        public bool Flat { get => _flat; set => _flat = value; }
        /// <summary>Loads a subtitle file (.srt / .vtt) and shows it (thread-safe). Returns the number of cues.</summary>
        public int LoadSubtitles(string path)
        {
            var t = SubtitleTrack.Load(path);
            _subs = t; _subsOn = t.Cues.Count > 0;
            _pendingToast = t.Cues.Count > 0 ? "Subtitles: " + System.IO.Path.GetFileName(path) : "No subtitles in " + System.IO.Path.GetFileName(path);
            return t.Cues.Count;
        }
        /// <summary>Subtitles shown (CC button, C key).</summary>
        public bool SubtitlesOn { get => _subsOn; set => _subsOn = value; }
        public bool HasSubtitles => _subs != null && _subs.Cues.Count > 0;
        private volatile SubtitleTrack _subs;
        private volatile bool _subsOn;

        /// <summary>Shows a short message in the player (thread-safe).</summary>
        public void ShowMessage(string text) => _pendingToast = text;
        /// <summary>Where F12 saves the side-by-side picture of the player.</summary>
        public static string PlayerSnapshotPath()
        {
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "snapshots");
            System.IO.Directory.CreateDirectory(dir);
            return System.IO.Path.Combine(dir, "player-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bmp");
        }

        private StereoInput _input;
        private volatile bool _flat, _detecting;
        private volatile string _pendingToast;
        private const float MaxStrength = 0.06f;

        // ================================================================ window, full screen, resize
        [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtrW(IntPtr h, int i, IntPtr v);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out D3D.RECT r);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint f);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT p, uint f);
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public D3D.RECT rcMonitor, rcWork; public uint dwFlags; }
        [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr m, ref MONITORINFO mi);
        [DllImport("user32.dll")] private static extern bool AdjustWindowRectEx(ref D3D.RECT r, uint style, bool menu, uint ex);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr h, ref POINT p);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] private static extern IntPtr SetCursor(IntPtr c);
        [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr h);
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr GetCapture();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int i);
        [DllImport("shell32.dll")] private static extern void DragAcceptFiles(IntPtr h, bool accept);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFileW(IntPtr hDrop, uint i, char[] buf, uint cch);
        [DllImport("shell32.dll")] private static extern void DragFinish(IntPtr hDrop);

        private const uint WsOverlapped = 0x00CF0000 | 0x10000000, WsPopup = 0x80000000 | 0x10000000;
        private static ushort _playerCls;
        private bool _full, _haveWindowRect;
        private D3D.RECT _windowRect;
        private IntPtr _arrow;

        private void CreatePlayerWindow()
        {
            if (_playerCls == 0)
            {
                var wc = new WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), style = 0x8 | 0x3, // CS_DBLCLKS | CS_HREDRAW | CS_VREDRAW
                    lpfnWndProc = GetProcAddress(GetModuleHandleW("user32.dll"), "DefWindowProcW"),
                    hInstance = GetModuleHandleW(null), hCursor = IntPtr.Zero, // no class cursor: the player sets (or hides) it
                    hbrBackground = GetStockObject(4 /*BLACK_BRUSH*/), lpszClassName = "OdySeePlayer3D",
                };
                _playerCls = RegisterClassExW(ref wc);
            }
            _arrow = LoadCursorW(IntPtr.Zero, (IntPtr)32512);
            D3D.RECT mon;
            string monName = _opt.OutputMonitor ?? _opt.WindowMonitor;
            if (monName == null || !FindMonitorRect(monName, out mon)) mon = PrimaryRect();
            var wr = WindowRectOn(mon);
            string title = _opt.Title ?? System.IO.Path.GetFileName(_opt.MediaFile);
            _hwnd = CreateWindowExW(0, "OdySeePlayer3D", "OdySee 3D Player · " + title, WsOverlapped, wr.Left, wr.Top, wr.Right - wr.Left, wr.Bottom - wr.Top, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx failed: " + Marshal.GetLastWin32Error());
            _windowRect = wr; _haveWindowRect = true;
            DragAcceptFiles(_hwnd, true);
            if (_opt.SubtitleFile != null) { try { _subs = SubtitleTrack.Load(_opt.SubtitleFile); _subsOn = _subs.Cues.Count > 0; } catch { } }
            SetForegroundWindow(_hwnd);
            if (_opt.OutputMonitor != null || _opt.StartFullScreen) SetFullScreen(true, mon);
            _lastActivity = _clock.Elapsed.TotalSeconds;
        }
        private bool _uiScaleInit;

        /// <summary>A window of 60 % of the monitor width with the video's aspect, centred.</summary>
        private D3D.RECT WindowRectOn(D3D.RECT mon)
        {
            float aspect = Math.Clamp(_eyeAspect, 0.5f, 3.6f);
            int mw = mon.Right - mon.Left, mh = mon.Bottom - mon.Top;
            int cw = (int)(mw * 0.6), ch = (int)(cw / aspect);
            if (ch > mh * 0.72) { ch = (int)(mh * 0.72); cw = (int)(ch * aspect); }
            var r = new D3D.RECT { Right = cw, Bottom = ch };
            AdjustWindowRectEx(ref r, WsOverlapped, false, 0);
            int w = r.Right - r.Left, h = r.Bottom - r.Top, x = mon.Left + (mw - w) / 2, y = mon.Top + (mh - h) / 2;
            return new D3D.RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
        }

        private static D3D.RECT PrimaryRect() => MonitorRect(MonitorFromPoint(default, 1 /*PRIMARY*/));
        private static D3D.RECT MonitorRect(IntPtr mon) { var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() }; GetMonitorInfoW(mon, ref mi); return mi.rcMonitor; }

        /// <summary>Full screen on the monitor the window is on (or <paramref name="target"/>), or back to the window.</summary>
        private void SetFullScreen(bool on, D3D.RECT? target = null)
        {
            if (on == _full || _hwnd == IntPtr.Zero) return;
            if (on)
            {
                if (GetWindowRect(_hwnd, out var wr) && wr.Right > wr.Left) { _windowRect = wr; _haveWindowRect = true; }
                var mr = target ?? MonitorRect(MonitorFromWindow(_hwnd, 2 /*NEAREST*/));
                SetWindowLongPtrW(_hwnd, -16, (IntPtr)(long)WsPopup);
                SetWindowPos(_hwnd, IntPtr.Zero, mr.Left, mr.Top, mr.Right - mr.Left, mr.Bottom - mr.Top, 0x20 | 0x40); // FRAMECHANGED | SHOWWINDOW
            }
            else
            {
                var wr = _haveWindowRect ? _windowRect : WindowRectOn(MonitorRect(MonitorFromWindow(_hwnd, 2)));
                SetWindowLongPtrW(_hwnd, -16, (IntPtr)(long)WsOverlapped);
                SetWindowPos(_hwnd, (IntPtr)(-2) /*NOTOPMOST*/, wr.Left, wr.Top, wr.Right - wr.Left, wr.Bottom - wr.Top, 0x20 | 0x40);
            }
            _full = on;
            PlayerActivity(on ? "Full screen  ·  Esc or double-click: window" : null);
        }

        /// <summary>Follows the window size: swap chain, side-by-side texture and the weaver's input.</summary>
        private void PlayerResize()
        {
            if (!GetClientRect(_hwnd, out var cr)) return;
            uint w = (uint)(cr.Right - cr.Left), h = (uint)(cr.Bottom - cr.Top);
            if (w < 16 || h < 16 || (w == _outW && h == _outH)) return;
            D3D.OMSetRT(_ctx, IntPtr.Zero);
            D3D.Release(_backRtv); D3D.Release(_back); _backRtv = _back = IntPtr.Zero;
            D3D.Flush(_ctx);
            D3D.Check(D3D.ResizeBuffers(_swap, w, h), "ResizeBuffers");
            _back = D3D.GetBuffer(_swap); _backRtv = D3D.CreateRTV(_dev, _back);
            _outW = w; _outH = h;
            if (_weaver != null) CreateSbs();
            UpdateUiScale();
        }

        // ================================================================ input: mouse, keys, drops
        private double _lastActivity, _toastUntil, _lastT, _lastEyes;
        private int _noFace; private bool _noFaceWarned;
        private float _mx = -1, _my = -1, _dragValue;
        private bool _inside;
        private POINT _lastScreen;
        private int _hoverId = -1, _dragId = -1;
        private double _lastDragSeek;

        private void PlayerActivity(string toast)
        {
            _lastActivity = _clock.Elapsed.TotalSeconds;
            if (toast != null) _pendingToast = toast;
        }

        private void PlayerMessage(uint msg, IntPtr wp, IntPtr lp)
        {
            switch (msg)
            {
                case 0x201: case 0x202: case 0x203: // left button down / up / double-click
                {
                    long l = lp.ToInt64();
                    int x = (short)(l & 0xFFFF), y = (short)((l >> 16) & 0xFFFF);
                    PlayerActivity(null);
                    var (u, v) = ClientToEye(x, y);
                    float px = u * EyeDisplayAspect(), py = v;
                    int id = _osdAlpha > 0.3f ? HitTest(px, py) : -1;
                    if (msg == 0x201)
                    {
                        SetCapture(_hwnd);
                        if (IsBar(id)) { _dragId = id; _dragValue = BarValue(id, px); ApplyBar(id, _dragValue, false); }
                        else if (id >= 0) Click(id);
                        else if (_modelList) { _modelList = false; _popDirty = true; }
                        else if (_popup && InPopup(px, py)) { }
                        else if (_popup) _popup = false;
                        else _player.TogglePause(); // click on the picture: play / pause
                    }
                    else if (msg == 0x202)
                    {
                        ReleaseCapture();
                        if (_dragId >= 0) { ApplyBar(_dragId, _dragValue, true); _dragId = -1; }
                    }
                    else
                    {
                        if (id < 0 && !_popup && !InPopup(px, py)) { _player.TogglePause(); SetFullScreen(!_full); } // undo the pause of the first click
                        else if (!IsBar(id)) Click(id);
                    }
                    break;
                }
                case 0x205: // right button up: on the 3D icon, the 3D modes
                {
                    long l = lp.ToInt64();
                    var (u, v) = ClientToEye((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF));
                    PlayerActivity(null);
                    if (HitTest(u * EyeDisplayAspect(), v) == (int)Osd.Toggle3D) { try { ModeMenuRequested?.Invoke(); } catch { } }
                    break;
                }
                case 0x20A: // wheel: volume
                {
                    int delta = (short)((wp.ToInt64() >> 16) & 0xFFFF);
                    _player.Volume += delta / 120.0 * 0.05;
                    PlayerActivity("Volume " + (int)Math.Round(_player.Volume * 100) + " %");
                    break;
                }
                case 0x233: // WM_DROPFILES
                {
                    var buf = new char[1024];
                    uint n = DragQueryFileW(wp, 0, buf, (uint)buf.Length);
                    DragFinish(wp);
                    if (n > 0)
                    {
                        var f = new string(buf, 0, (int)n);
                        if (SubtitleTrack.IsSubtitleFile(f)) { try { LoadSubtitles(f); } catch (Exception ex) { _pendingToast = "Subtitles: " + ex.Message; } }
                        else { try { MediaDropped?.Invoke(f); } catch { } }
                    }
                    break;
                }
            }
        }

        /// <summary>Client pixel → eye coordinates (0..1). Woven or anaglyph: the whole window is one view; plain SBS: either half.</summary>
        private (float u, float v) ClientToEye(int x, int y)
        {
            float u = x / (float)Math.Max(1, _outW), v = y / (float)Math.Max(1, _outH);
            if (!_woven && Settings.Output == StereoOutput.SideBySide) u = u * 2 - MathF.Floor(u * 2);
            return (u, v);
        }

        /// <summary>Width / height of one eye as the viewer sees it (half-SBS panels like the Odyssey stretch each eye to full width).</summary>
        private float EyeDisplayAspect()
        {
            float w = _outW, h = Math.Max(1, _outH);
            if (Settings.Output == StereoOutput.SideBySide && _outW >= 3 * _outH) w /= 2;
            return w / h;
        }

        // ================================================================ on-screen controls
        // Layout (eye units: x 0..aspect, y 0..1): the time bar runs along the bottom edge close to the screen plane; the buttons
        // float in a row above it, further in front; title and close button at the top. Icons are vector shapes (signed distance
        // functions in the shader, like SVG paths): crisp and anti-aliased in both eyes at any size.
        private enum Osd { ShadeBottom, ShadeTop, Sub0, Sub1, Seek, Pill, Time, Play, Back, Fwd, Mute, Volume, Depth, AI, CC, Toggle3D, Swap, Full, Title, Close, BigPlay, Thumb, ThumbTime,
            PopPanel, PopText, PopDrop, ListPanel, Item0, Item1, Item2, Item3, Item4, ListText, PopL0, PopL1, PopL2, PopL3, PopL4, PopL5, PopL6, PopR0, PopR1, PopR2, PopR3, PopR4, PopR5, PopR6, ToastPanel, Toast, Count }
        private const int GPlay = 0, GPause = 1, GBack = 2, GFwd = 3, GFull = 4, GWindow = 5, GVol = 6, GMute = 7, GClose = 8, G3D = 9, GSwap = 10, GCC = 11, GAI = 12, GLeft = 13, GRight = 14, GDown = 15;
        private struct OsdItem { public int Id, Kind, Glyph; public float Cx, Cy, Hx, Hy, Disp, Alpha, Value, ShadowDisp; public bool Active; }
        private readonly List<OsdItem> _items = new();
        private readonly float[] _hover = new float[(int)Osd.Count];
        private float _osdAlpha = 1, _toastAlpha, _thumbAlpha, _uiScale = 1;
        private void UpdateUiScale()
        {
            var mon = MonitorRect(MonitorFromWindow(_hwnd, 2));
            float monH = Math.Max(1, mon.Bottom - mon.Top), A = EyeDisplayAspect();
            _uiScale = Math.Clamp(monH / Math.Max(1, _outH), 1f, Math.Min(2.2f, A / 2 / 0.56f)); // the left, middle and right groups must not overlap
        }
        private IntPtr _psOsd, _osdCb, _blend, _atlas, _atlasSrv;
        private const int AtlasW = 2048, AtlasH = 640, Cell = 128, MaxItems = 48; // rows: glyphs, 2 × text slots, 2 subtitle lines (full width)
        private const float BarY = 0.972f, RowY = 0.918f;
        private string _timeText = "", _statusText = "", _thumbText = "", _subText;
        private readonly float[] _subPx = new float[2];   // measured width of each subtitle line (atlas pixels)
        private int _subLines;
        private bool _atlasDirty = true;

        private const string OsdHlsl = @"
Texture2D<float4> Atlas : register(t0);
Texture2D<float4> Thumb : register(t1);
SamplerState Lin : register(s0);
cbuffer O : register(b0)
{
    float4 G0;   // eye display aspect, pixel size (1 / eye height), layout (0 = SBS halves, 1 = one view), -
    float4 G1;   // item count, -, cursor on, cursor disparity
    float4 G2;   // cursor x, y, size, alpha
    float4 G3;   // glyph cell width, cell height (atlas uv), source layout (0 2D, 1 SBS, 2 TB), thumbnail ready
    float4 E[144];
};
Texture2D<float4> Pop : register(t2);
struct V { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
void Over(inout float4 acc, float3 rgb, float a) { acc.rgb = rgb * a + acc.rgb * (1 - a); acc.a = a + acc.a * (1 - a); }
float Cov(float d, float aa) { return saturate(0.5 - d / aa); }
float SdRound(float2 p, float2 h, float r) { float2 q = abs(p) - h + r; return length(max(q, 0)) + min(max(q.x, q.y), 0) - r; }
float Seg(float2 p, float2 a, float2 b) { float2 pa = p - a, ba = b - a; return length(pa - ba * saturate(dot(pa, ba) / dot(ba, ba))); }
float SdTri(float2 p, float2 p0, float2 p1, float2 p2)
{
    float2 e0 = p1 - p0, e1 = p2 - p1, e2 = p0 - p2, v0 = p - p0, v1 = p - p1, v2 = p - p2;
    float2 q0 = v0 - e0 * saturate(dot(v0, e0) / dot(e0, e0));
    float2 q1 = v1 - e1 * saturate(dot(v1, e1) / dot(e1, e1));
    float2 q2 = v2 - e2 * saturate(dot(v2, e2) / dot(e2, e2));
    float s = sign(e0.x * e2.y - e0.y * e2.x);
    float2 d = min(min(float2(dot(q0, q0), s * (v0.x * e0.y - v0.y * e0.x)), float2(dot(q1, q1), s * (v1.x * e1.y - v1.y * e1.x))), float2(dot(q2, q2), s * (v2.x * e2.y - v2.y * e2.x)));
    return -sqrt(d.x) * sign(d.y);
}
float Speaker(float2 q) { return min(SdRound(q - float2(-0.30, 0), float2(0.10, 0.13), 0.03), SdTri(q, float2(-0.26, 0), float2(0.02, -0.34), float2(0.02, 0.34)) - 0.02); }
float Arc(float2 q, float r, float w) { return max(max(abs(length(q - float2(-0.05, 0)) - r) - w, 0.12 - q.x), abs(q.y) - 0.9 * (q.x + 0.05)); }
// icon outlines in button units (radius 1, y down): filled shapes and 0.07-wide strokes
float Icon(int g, float2 q)
{
    const float w = 0.105;
    if (g == 0) return SdTri(q, float2(-0.22, -0.36), float2(-0.22, 0.36), float2(0.40, 0)) - 0.07;
    if (g == 1) return min(SdRound(q - float2(-0.18, 0), float2(0.11, 0.36), 0.06), SdRound(q - float2(0.18, 0), float2(0.11, 0.36), 0.06));
    if (g == 2 || g == 3)
    {
        float2 r = g == 3 ? float2(-q.x, q.y) : q;
        return min(SdTri(r, float2(0.02, -0.28), float2(0.02, 0.28), float2(-0.36, 0)), SdTri(r, float2(0.40, -0.28), float2(0.40, 0.28), float2(0.02, 0))) - 0.06;
    }
    if (g == 4 || g == 5)
    {
        float2 a = abs(q), c = g == 4 ? float2(0.40, 0.40) : float2(0.16, 0.16), o = g == 4 ? float2(-0.20, -0.20) : float2(0.22, 0.22);
        return min(Seg(a, c, float2(c.x + o.x, c.y)), Seg(a, c, float2(c.x, c.y + o.y))) - w;
    }
    if (g == 6) return min(Speaker(q), min(Arc(q, 0.30, w), Arc(q, 0.50, w)));
    if (g == 7) return min(Speaker(q), min(Seg(q, float2(0.16, -0.16), float2(0.46, 0.16)), Seg(q, float2(0.16, 0.16), float2(0.46, -0.16))) - w);
    if (g == 8) return min(Seg(q, float2(-0.30, -0.30), float2(0.30, 0.30)), Seg(q, float2(-0.30, 0.30), float2(0.30, -0.30))) - w;
    if (g == 13 || g == 14) { float2 r = g == 14 ? float2(-q.x, q.y) : q; return min(Seg(r, float2(0.12, -0.32), float2(-0.16, 0)), Seg(r, float2(-0.16, 0), float2(0.12, 0.32))) - w; }
    if (g == 10)
    {
        float t = min(min(Seg(q, float2(-0.38, -0.17), float2(0.38, -0.17)), Seg(q, float2(0.38, -0.17), float2(0.20, -0.33))), Seg(q, float2(0.38, -0.17), float2(0.20, -0.01)));
        float b = min(min(Seg(q, float2(0.38, 0.17), float2(-0.38, 0.17)), Seg(q, float2(-0.38, 0.17), float2(-0.20, 0.01))), Seg(q, float2(-0.38, 0.17), float2(-0.20, 0.33)));
        return min(t, b) - w;
    }
    return 1;
}
float4 PSOsd(V i) : SV_Target
{
    float A = G0.x, px = G0.y, aa = px * 1.4;
    float side = 0; float2 uv = i.uv;
    if (G0.z < 0.5) { side = i.uv.x < 0.5 ? 1 : -1; uv.x = frac(i.uv.x * 2); }   // left half = left eye
    float2 p0 = float2(uv.x * A, uv.y);
    float4 acc = 0;
    int n = (int)G1.x;
    [loop] for (int k = 0; k < n; k++)
    {
        float4 a = E[k * 3], b = E[k * 3 + 1], c = E[k * 3 + 2];
        float al = b.w; if (al <= 0.002) continue;
        // crossed disparity: the left eye sees the item shifted right, the right eye shifted left, so it floats in front
        float2 p = p0 - float2(side * b.z * A, 0) - a.xy;
        float2 ps = p0 - float2(side * c.w * A, 0) - a.xy;   // the same point on the plane the shadow falls on
        int kind = (int)b.x;
        if (kind == 5)        // soft shade behind the controls (b.y: 0 bottom, 1 top)
        {
            float y = b.y > 0.5 ? 1 - uv.y : uv.y;
            Over(acc, 0, smoothstep(1 - a.w * 2, 1, y) * 0.55 * al);
        }
        else if (kind == 0)   // glass panel (messages)
        {
            float d = SdRound(p, a.zw, c.y > 0.5 ? a.w : min(a.w, 0.03));   // c.y = 1: pill (fully rounded ends)
            Over(acc, float3(0.03, 0.045, 0.08), Cov(d, aa) * 0.72 * al);
            Over(acc, float3(0.35, 0.85, 0.95), Cov(abs(d + px * 1.6) - px * 1.6, aa) * 0.35 * al);
        }
        else if (kind == 1)   // button: vector icon, a circle only on hover (c.x) or when active (c.z); b.y = icon
        {
            float r = a.z * (1 + 0.25 * c.x);
            bool act = c.z > 0.5, big = c.y > 0.5;
            float d = length(p) - r;
            float ring = px * 2.2;
            if (big)          // play buttons: always a circle, blue on hover
            {
                Over(acc, lerp(float3(0.03, 0.045, 0.08), float3(0.10, 0.50, 0.95), c.x), Cov(d, aa) * (0.55 + 0.4 * c.x) * al);
                Over(acc, lerp(float3(1, 1, 1), float3(0.45, 0.75, 1.0), c.x), Cov(abs(d + ring) - ring, aa) * 0.9 * al);
            }
            else
            {
                float fill = act ? 0.50 + 0.25 * c.x : 0.18 * c.x;
                if (fill > 0) Over(acc, act ? float3(0.0, 0.58, 0.70) : float3(1, 1, 1), Cov(d, aa) * fill * al);
                if (c.x > 0.01) Over(acc, float3(0.35, 0.95, 1.0), Cov(abs(d + ring) - ring, aa) * c.x * al);
            }
            int g = (int)b.y;
            if (g == 11)      // CC: rounded box outline + lettering
            {
                float2 qq = p / r;
                Over(acc, 1, Cov((abs(SdRound(qq, float2(0.48, 0.34), 0.12)) - 0.085) * r, aa) * al);
                float2 t = qq * 0.5 / 0.62 + 0.5;
                if (all(t >= 0) && all(t <= 1)) Over(acc, 1, Atlas.SampleLevel(Lin, float2((11 + t.x) * G3.x, t.y * G3.y), 0).g * al);
            }
            else if (g == 9 || g == 12)  // '3D' / 'AI' lettering from the text atlas
            {
                float2 t = p / (r * 0.85) * 0.5 + 0.5;
                if (all(t >= 0) && all(t <= 1)) Over(acc, 1, Atlas.SampleLevel(Lin, float2((g + t.x) * G3.x, t.y * G3.y), 0).g * al);
            }
            else
            {
                // a soft dark halo at the icon's own depth keeps it readable on bright video without a ghost-like offset copy
                float di = Icon(g, p / r) * r;
                Over(acc, 0, saturate(0.5 - (di - px * 3) / (px * 6)) * 0.35 * al);
                Over(acc, 0.92, Cov(di, aa) * al);
            }
        }
        else if (kind == 2)   // slider: c.y = value, c.x = hover (thicker, knob)
        {
            float hh = a.w * (1 + 0.8 * c.x);
            float d = SdRound(p, float2(a.z, hh), hh);

            Over(acc, 1, Cov(d, aa) * 0.30 * al);
            float fx = -a.z + 2 * a.z * saturate(c.y);
            Over(acc, float3(0.1, 0.85, 0.95), Cov(max(d, p.x - fx), aa) * 0.95 * al);
            float kr = a.w * (1.2 + 1.8 * c.x);
            float dk = length(p - float2(fx, 0)) - kr;
            Over(acc, 1, Cov(dk, aa) * al);
        }
        else if (kind == 6)   // subtitle line: dark box sized to the text, white lettering from atlas row 3 + b.y (centred, full width)
        {
            float d = SdRound(p, float2(a.z + a.w * 0.45, a.w * 0.78), a.w * 0.3);
            Over(acc, 0, Cov(d, aa) * 0.62 * al);
            float2 at = float2(0.5 + p.x / (2 * a.w) * 128.0 / 2048.0, (3 + b.y + 0.5 + p.y / (2 * a.w)) * G3.y);
            if (abs(p.x) < a.z + a.w * 0.2 && abs(p.y) < a.w) Over(acc, 1, Atlas.SampleLevel(Lin, at, 0).g * al);
        }
        else if (kind == 7)   // AI panel text (its own canvas: top half = the rows, bottom half = the model list)
        {
            float2 t = (p + a.zw) / (2 * a.zw);
            if (all(t >= 0) && all(t <= 1)) Over(acc, 0.94, Pop.SampleLevel(Lin, float2(t.x, (b.y + t.y) * 0.5), 0).g * al);
        }
        else if (kind == 8)   // dropdown field / list row: soft fill on hover, cyan when selected (c.z)
        {
            float d = SdRound(p, a.zw, min(a.w, 0.012));
            float f = c.z > 0.5 ? 0.30 + 0.2 * c.x : 0.06 + 0.16 * c.x;
            Over(acc, c.z > 0.5 ? float3(0.0, 0.58, 0.70) : float3(1, 1, 1), Cov(d, aa) * f * al);
            Over(acc, float3(0.35, 0.95, 1.0), Cov(abs(d + px) - px, aa) * (0.25 + 0.6 * c.x) * al);
        }
        else if (kind == 4)   // preview thumbnail: the left eye of the frame at the hovered time
        {
            float d = SdRound(p, a.zw, 0.012);

            float2 t = saturate((p + a.zw) / (2 * a.zw));
            if (G3.z > 1.5) t.y *= 0.5; else if (G3.z > 0.5) t.x *= 0.5;
            float3 col = G3.w > 0.5 ? Thumb.SampleLevel(Lin, t, 0).rgb : float3(0.05, 0.07, 0.1);
            Over(acc, col, Cov(d, aa) * al);
            Over(acc, 1, Cov(abs(d + px) - px, aa) * 0.85 * al);
        }
        else                  // text from an atlas slot (b.y: 0 time, 1 title, 2 preview time, 3 message)
        {
            float2 t = (p + a.zw) / (2 * a.zw);
            if (all(t >= 0) && all(t <= 1))
            {
                float row = 1 + floor(b.y / 2), col = b.y - floor(b.y / 2) * 2;
                float2 at = float2((col + t.x) * 0.5, (row + t.y) * G3.y);
                Over(acc, 0.92, Atlas.SampleLevel(Lin, at, 0).g * al);
            }
        }
    }
    if (G1.z > 0.5)           // 3D cursor in front of the controls
    {
        float s = G2.z, ca = G2.w;
        float2 q = (p0 - float2(side * G1.w * A, 0) - G2.xy) / s;
        float2 qs = (p0 - float2(side * (G1.w - 0.004) * A, 0) - G2.xy) / s - float2(0.12, 0.20);
        float d = SdTri(q, float2(0, 0), float2(0, 1), float2(0.70, 0.72)) * s;
        float dsh = SdTri(qs, float2(0, 0), float2(0, 1), float2(0.70, 0.72)) * s;

        Over(acc, 0, Cov(d - s * 0.12, aa) * 0.95 * ca);
        Over(acc, 1, Cov(d, aa) * ca);
    }
    return acc;   // premultiplied
}";

        private void InitOsd()
        {
            _psOsd = D3D.CreatePS(_dev, D3D.Compile(OsdHlsl, "PSOsd", "ps_5_0"));
            _osdCb = D3D.CreateBuffer(_dev, new D3D.BUFFER_DESC { ByteWidth = 64 + 144 * 16 /* 4 header float4 + E[144] */, Usage = D3D.D3D11_USAGE_DYNAMIC, BindFlags = D3D.BIND_CONSTANT_BUFFER, CPUAccessFlags = D3D.CPU_ACCESS_WRITE });
            _blend = D3D.CreatePremultipliedBlend(_dev);
            _atlas = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = AtlasW, Height = AtlasH, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_SHADER_RESOURCE });
            _atlasSrv = D3D.CreateSRV(_dev, _atlas);
            _thumbTex = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = ThumbW, Height = ThumbH, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_RENDER_TARGET | D3D.BIND_SHADER_RESOURCE });
            _thumbSrv = D3D.CreateSRV(_dev, _thumbTex);
        }

        private void CleanupPlayer()
        {
            StopAhead(); ReleaseRing();
            D3D.Release(_popSrv); D3D.Release(_popTex); _popSrv = _popTex = IntPtr.Zero;
            foreach (var p in new[] { _atlasSrv, _atlas, _blend, _osdCb, _psOsd, _anaStage, _anaRtv, _anaTex, _thumbSrv, _thumbTex }) D3D.Release(p);
            _atlasSrv = _atlas = _blend = _osdCb = _psOsd = _anaStage = _anaRtv = _anaTex = _thumbSrv = _thumbTex = IntPtr.Zero;
            if (_pendingEngine != null) { var t = _pendingEngine; _pendingEngine = null; t.ContinueWith(x => { if (x.Status == TaskStatus.RanToCompletion) x.Result.Dispose(); }); }
            var tp = _thumbTask; _thumbTask = null;
            try { _thumbPlayer?.Dispose(); } catch { }
            _thumbPlayer = null;
            tp?.ContinueWith(x => { if (x.Status == TaskStatus.RanToCompletion) try { x.Result.Dispose(); } catch { } });
        }

        // ---------------------------------------------------------------- preview thumbnails: a second, silent decoder seeks to the hovered time
        private const int ThumbW = 640, ThumbH = 360;
        private IntPtr _thumbTex, _thumbSrv;
        private MediaFilePlayer _thumbPlayer;
        private Task<MediaFilePlayer> _thumbTask;
        private bool _thumbReady;
        private double _thumbWant = -1, _thumbAsked = -1, _thumbAskedAt;

        private void UpdateThumb(double want, double t)
        {
            if (_thumbPlayer == null)
            {
                if (_thumbTask == null)
                {
                    var dev = _dev; var file = _opt.MediaFile;
                    _thumbTask = Task.Run(() => { var p = new MediaFilePlayer(dev, file); p.Muted = true; p.Volume = 0; p.Pause(); return p; });
                }
                else if (_thumbTask.IsCompleted)
                {
                    if (_thumbTask.Status == TaskStatus.RanToCompletion) _thumbPlayer = _thumbTask.Result;
                    else _thumbTask = Task.FromResult<MediaFilePlayer>(null); // no previews (e.g. the stream refuses a second connection)
                }
                if (_thumbPlayer == null) return;
            }
            // seek at most ~8× a second, only when the hovered time moved
            if (want >= 0 && Math.Abs(want - _thumbAsked) > 0.25 && t - _thumbAskedAt > 0.12) { _thumbPlayer.Seek(want); _thumbAsked = want; _thumbAskedAt = t; }
            if (_thumbPlayer.TransferFrame(_thumbTex, ThumbW, ThumbH)) _thumbReady = true;
        }

        private static float Approach(float v, float target, float step) => v < target ? Math.Min(target, v + step) : Math.Max(target, v - step);
        private static string Fmt(double s) { var t = TimeSpan.FromSeconds(Math.Max(0, double.IsNaN(s) ? 0 : s)); return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss"); }

        private void UpdateOsd()
        {
            double t = _clock.Elapsed.TotalSeconds; float dt = (float)Math.Clamp(t - _lastT, 0, 0.1); _lastT = t;
            if (!_uiScaleInit) { _uiScaleInit = true; UpdateUiScale(); }
            var toast = Interlocked.Exchange(ref _pendingToast, null);
            if (toast != null) { _statusText = toast; _atlasDirty = true; _toastUntil = t + 2.4; }

            // pointer: polled every frame, so hover follows the mouse even between messages
            GetCursorPos(out var sp); var cp = sp; ScreenToClient(_hwnd, ref cp);
            bool captured = GetCapture() == _hwnd;
            bool inside = cp.X >= 0 && cp.Y >= 0 && cp.X < _outW && cp.Y < _outH && (captured || WindowFromPoint(sp) == _hwnd);
            if (sp.X != _lastScreen.X || sp.Y != _lastScreen.Y) { if (inside) _lastActivity = t; _lastScreen = sp; }
            _inside = inside;
            float A = EyeDisplayAspect();
            var (u, v) = ClientToEye(cp.X, cp.Y); _mx = u * A; _my = v;

            bool paused = _player.IsPaused || _player.IsEnded;
            bool show = paused || _dragId >= 0 || _popup || t - _lastActivity < 2.5 || (inside && _my > 0.85f);
            _osdAlpha = Approach(_osdAlpha, show ? 1 : 0, dt * (show ? 8f : 2.5f));
            _toastAlpha = Approach(_toastAlpha, t < _toastUntil ? 1 : 0, dt * 5f);
            if (_weaver != null && t - _lastEyes > 1) { _lastEyes = t; try { var e = _weaver.Eyes(); Stats.Weaver = $"LeiaSR weaver, eyes L({e.lx:0},{e.ly:0},{e.lz:0}) R({e.rx:0},{e.ry:0},{e.rz:0}) mm"; bool none = Math.Abs(e.lx - e.rx) < 20; _noFace = none ? _noFace + 1 : 0; if (_noFace == 5) _pendingToast = "No face found: sit centred, ~60 cm away"; else if (!none && _noFaceWarned) _pendingToast = "Eye tracking: face found"; _noFaceWarned = _noFace >= 5; } catch { } }
            // woven: OdySee's 3D cursor replaces the pointer (one cursor at the controls' depth); otherwise the normal arrow
            if (inside) SetCursor(_woven || _osdAlpha < 0.05f ? IntPtr.Zero : _arrow);

            string tt = Fmt(_player.Position) + " / " + Fmt(_player.Duration);
            if (tt != _timeText) { _timeText = tt; _atlasDirty = true; }
            var subs = _subs;
            string st = _subsOn && subs != null ? subs.At(_player.Position) : null;
            if (st != _subText) { _subText = st; _atlasDirty = true; }

            Layout(A, paused);
            _hoverId = inside && _osdAlpha > 0.3f ? HitTest(_mx, _my) : -1;
            for (int i = 0; i < _hover.Length; i++) _hover[i] = Approach(_hover[i], i == _hoverId || i == _dragId ? 1 : 0, dt * 9f);
            if (_dragId >= 0) { _dragValue = BarValue(_dragId, _mx); ApplyBar(_dragId, _dragValue, false); }

            // preview while hovering or scrubbing the time bar
            bool preview = (_hoverId == (int)Osd.Seek || _dragId == (int)Osd.Seek) && _player.Duration > 0;
            _thumbAlpha = Approach(_thumbAlpha, preview ? 1 : 0, dt * 10f);
            if (preview)
            {
                double want = BarValue((int)Osd.Seek, _mx) * _player.Duration;
                _thumbWant = want;
                UpdateThumb(want, t);
                string th = Fmt(want); if (th != _thumbText) { _thumbText = th; _atlasDirty = true; }
                Layout(A, paused); // adds the preview items
            }
            else if (_thumbPlayer != null) UpdateThumb(-1, t);
            if (_atlasDirty) { _atlasDirty = false; RenderAtlas(); }
            if (_popup && _popDirty) { _popDirty = false; RenderPopup(); }
        }

        private void Add(Osd id, int kind, int glyph, float cx, float cy, float hx, float hy, float disp, float alpha, float value = 0, bool active = false, float shadow = 0.0015f)
            => _items.Add(new OsdItem { Id = (int)id, Kind = kind, Glyph = glyph, Cx = cx, Cy = cy, Hx = hx, Hy = hy, Disp = disp, Alpha = alpha, Value = value, Active = active, ShadowDisp = shadow });

        /// <summary>
        /// Time bar along the bottom (disparity 0.15 %). Above it, floating at 0.6 % (hovered +0.4 %): volume and time on the left,
        /// a glass pill with back / play / forward in the middle, CC / 3D / full screen on the right. Subtitles sit at 0.3 %.
        /// </summary>
        private void Layout(float A, bool paused)
        {
            _items.Clear();
            float S = _uiScale;
            float Yb(float v) => 1 - (1 - v) * S;   // anchored to the bottom edge
            float a = _osdAlpha, sd = 0f, bd = 0f, y = Yb(RowY); // controls on the screen plane; hover brings one forward
            double dur = _player.Duration;
            float val = _dragId == (int)Osd.Seek ? _dragValue : dur > 0 ? (float)(_player.Position / dur) : 0;
            Add(Osd.ShadeBottom, 5, 0, A / 2, 0.5f, A / 2, 0.11f * S, 0, a);
            Add(Osd.ShadeTop, 5, 1, A / 2, 0.5f, A / 2, 0.07f * S, 0, a);
            // subtitles: above the controls while they show, lower when they are hidden
            if (_subText != null && _subLines > 0)
            {
                float hy = 0.024f * S, gap = hy * 2.05f, by = Yb(0.90f - 0.10f * _osdAlpha);
                for (int l = _subLines - 1, row = 0; l >= 0; l--, row++)
                {
                    float w = _subPx[l] / 128f * 2 * hy / 2;
                    Add(l == 0 ? Osd.Sub0 : Osd.Sub1, 6, l, A / 2, by - row * gap, w, hy, 0.0015f, 1, shadow: 0);
                }
            }
            Add(Osd.Seek, 2, 0, A / 2, Yb(BarY), A / 2 - 0.03f * S, 0.0042f * S, sd, a, val, shadow: 0);
            // left: volume, time
            Add(Osd.Mute, 1, _player.Muted ? GMute : GVol, 0.05f * S, y, 0.019f * S, 0.019f * S, bd, a, shadow: sd);
            Add(Osd.Volume, 2, 0, 0.125f * S, y, 0.045f * S, 0.0036f * S, bd, a, (float)_player.Volume, shadow: sd);
            Add(Osd.Time, 3, 0, (0.19f + 0.12f) * S, y, 0.12f * S, 0.015f * S, bd, a, shadow: sd);
            // middle: the pill
            float py = y - 0.008f * S;
            Add(Osd.Pill, 0, 0, A / 2, py, 0.112f * S, 0.026f * S, 0, a, 1, shadow: 0);
            Add(Osd.Back, 1, GBack, A / 2 - 0.072f * S, py, 0.021f * S, 0.021f * S, bd, a, shadow: 0);
            Add(Osd.Play, 1, paused ? GPlay : GPause, A / 2, py, 0.042f * S, 0.042f * S, bd, a, 1, shadow: 0);
            Add(Osd.Fwd, 1, GFwd, A / 2 + 0.072f * S, py, 0.021f * S, 0.021f * S, bd, a, shadow: 0);
            // right: AI (2D videos), CC, 3D, full screen
            if (_input == StereoInput.Mono2D && !_detecting) Add(Osd.AI, 1, GAI, A - 0.23f * S, y, 0.02f * S, 0.02f * S, bd, a, active: _popup, shadow: sd);
            if (_popup && _input == StereoInput.Mono2D)
            {
                float pa = Math.Max(a, 0.9f), pcx = A - 0.25f * S, pcy = Yb(PopCy), vx = pcx + 0.07f * S;
                Add(Osd.PopPanel, 0, 0, pcx, pcy, PopHx * S, PopHy * S, 0, pa, shadow: 0);
                Add(Osd.PopText, 7, 0, pcx, pcy, PopHx * S, PopHy * S, 0, pa, shadow: 0);
                // row 0: the model as a dropdown (click the value), the others as ‹ value › steppers
                Add(Osd.PopDrop, 8, 0, vx, Yb(PopRowY(0)), 0.11f * S, 0.02f * S, 0, pa, active: _modelList, shadow: 0);
                for (int i = 1; i < 7; i++)
                {
                    float ry = Yb(PopRowY(i));
                    Add(Osd.PopL0 + i, 1, GLeft, vx - 0.085f * S, ry, 0.016f * S, 0.016f * S, 0, pa, shadow: 0);
                    Add(Osd.PopR0 + i, 1, GRight, vx + 0.085f * S, ry, 0.016f * S, 0.016f * S, 0, pa, shadow: 0);
                }
                if (_modelList)
                {
                    var ms = PopModels; int n = Math.Min(5, ms.Count);
                    float top = Yb(PopRowY(0)) + 0.026f * S, rh = ListRow * S, lhx = ListHx * S;
                    Add(Osd.ListPanel, 0, 0, vx, top + n * rh / 2 + 0.006f * S, lhx + 0.008f * S, n * rh / 2 + 0.008f * S, 0, 1, 0, shadow: 0);
                    for (int k = 0; k < n; k++)
                        Add(Osd.Item0 + k, 8, 0, vx, top + 0.006f * S + (k + 0.5f) * rh, lhx, rh / 2 - 0.002f * S, 0, 1, active: ms[k].Id == (_popModelId ?? _opt.Model?.Id), shadow: 0);
                    Add(Osd.ListText, 7, 1, vx, top + 0.006f * S + lhx * PopH / (float)PopW, lhx, lhx * PopH / (float)PopW, 0, 1, shadow: 0);
                }
            }
            Add(Osd.CC, 1, GCC, A - 0.17f * S, y, 0.02f * S, 0.02f * S, bd, a, active: _subsOn && HasSubtitles, shadow: sd);
            Add(Osd.Toggle3D, 1, G3D, A - 0.11f * S, y, 0.02f * S, 0.02f * S, bd, a, active: !_flat && !_detecting, shadow: sd);
            Add(Osd.Full, 1, _full ? GWindow : GFull, A - 0.05f * S, y, 0.021f * S, 0.021f * S, bd, a, shadow: sd);
            // top
            Add(Osd.Title, 3, 1, (0.04f + 0.16f) * S, 0.055f * S, 0.16f * S, 0.02f * S, bd, a, shadow: sd);
            Add(Osd.Close, 1, GClose, A - 0.055f * S, 0.055f * S, 0.019f * S, 0.019f * S, bd, a, shadow: sd);
            if (_thumbAlpha > 0.01f)
            {
                float th = 0.085f * S, tw = th * Math.Clamp(_eyeAspect, 0.6f, 2.4f);
                float tx = Math.Clamp(_mx, 0.03f + tw, A - 0.03f - tw), ty = Yb(BarY) - 0.045f * S - th;
                Add(Osd.Thumb, 4, 0, tx, ty, tw, th, 0f, _thumbAlpha, shadow: sd);
                Add(Osd.ThumbTime, 3, 2, tx + 0.105f * S, ty + th + 0.022f * S, 0.12f * S, 0.015f * S, 0f, _thumbAlpha, shadow: sd);
            }
            if (_toastAlpha > 0.01f)
            {
                Add(Osd.ToastPanel, 0, 0, A / 2, 0.15f * S, 0.21f * S, 0.03f * S, 0f, _toastAlpha, shadow: 0);
                Add(Osd.Toast, 3, 3, A / 2, 0.15f * S, 0.2f * S, 0.025f * S, 0f, _toastAlpha);
            }
        }

        private static bool IsBar(int id) => id == (int)Osd.Seek || id == (int)Osd.Volume || id == (int)Osd.Depth;
        private static bool Clickable(int id) => id != (int)Osd.ListPanel && id != (int)Osd.ListText && id != (int)Osd.ShadeBottom && id != (int)Osd.ShadeTop && id != (int)Osd.Time && id != (int)Osd.Title && id != (int)Osd.Pill && id != (int)Osd.Sub0 && id != (int)Osd.Sub1 && id != (int)Osd.PopPanel && id != (int)Osd.PopText
            && id != (int)Osd.Thumb && id != (int)Osd.ThumbTime && id != (int)Osd.ToastPanel && id != (int)Osd.Toast;

        private int HitTest(float x, float y)
        {
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                var e = _items[i]; if (!Clickable(e.Id)) continue;
                if (e.Kind == 8) { if (Math.Abs(x - e.Cx) <= e.Hx && Math.Abs(y - e.Cy) <= e.Hy) return e.Id; continue; }
                if (e.Kind == 1) { float r = e.Hx * (1 + 0.25f * _hover[e.Id]) + 0.01f; if ((x - e.Cx) * (x - e.Cx) + (y - e.Cy) * (y - e.Cy) <= r * r) return e.Id; }
                else if (e.Kind == 2)
                {
                    float hy = e.Id == (int)Osd.Seek ? 0.02f : 0.016f; // the time bar: its whole bottom strip
                    if (Math.Abs(x - e.Cx) <= e.Hx + 0.01f && (e.Id == (int)Osd.Seek ? y >= e.Cy - hy : Math.Abs(y - e.Cy) <= hy)) return e.Id;
                }
            }
            return -1;
        }

        private float BarValue(int id, float x)
        {
            foreach (var e in _items) if (e.Id == id) return Math.Clamp((x - (e.Cx - e.Hx)) / (2 * e.Hx), 0, 1);
            return 0;
        }

        private void ApplyBar(int id, float v, bool final)
        {
            double t = _clock.Elapsed.TotalSeconds;
            if (id == (int)Osd.Seek) { if (final || t - _lastDragSeek > 0.15) { _lastDragSeek = t; _player.Seek(v * _player.Duration); } }
            else if (id == (int)Osd.Volume) { _player.Volume = v; _pendingToast = "Volume " + (int)Math.Round(v * 100) + " %"; }
            else if (id == (int)Osd.Depth) { Settings.Strength = v * MaxStrength; _pendingToast = "3D depth " + (int)Math.Round(v * 100) + " %"; }
        }

        private void Click(int id)
        {
            switch ((Osd)id)
            {
                case Osd.Play: case Osd.BigPlay: _player.TogglePause(); break;
                case Osd.Back: _player.Seek(_player.Position - 10); PlayerActivity("− 10 s"); break;
                case Osd.Fwd: _player.Seek(_player.Position + 10); PlayerActivity("+ 10 s"); break;
                case Osd.Mute: _player.Muted = !_player.Muted; PlayerActivity(_player.Muted ? "Muted" : "Sound on"); break;
                case Osd.Full: SetFullScreen(!_full); break;
                case Osd.Close: _stop = true; break;
                case Osd.Toggle3D: if (!_detecting) { _flat = !_flat; SetWeaving(!_flat); PlayerActivity(_flat ? "2D" : "3D on"); try { ThreeDChanged?.Invoke(!_flat); } catch { } } break;
                case Osd.Swap: Settings.SwapEyes = !Settings.SwapEyes; PlayerActivity(Settings.SwapEyes ? "Eyes swapped" : "Eyes normal"); break;
                case Osd.CC: ToggleSubtitles(); break;
                case Osd.AI: _popup = !_popup; _modelList = false; if (_popup) _popDirty = true; break;
                case Osd.PopDrop: _modelList = !_modelList; _popDirty = true; break;
                case Osd.Item0: case Osd.Item1: case Osd.Item2: case Osd.Item3: case Osd.Item4:
                {
                    var ms = PopModels; int k = id - (int)Osd.Item0;
                    if (k < ms.Count) { SetDepthModel(ms[k], _opt.DynamicHeight); _popModelName = ms[k].Name; _popModelId = ms[k].Id; RaiseDepthChanged(); }
                    _modelList = false; _popDirty = true; break;
                }
                case Osd.PopL0: case Osd.PopL1: case Osd.PopL2: case Osd.PopL3: case Osd.PopL4: case Osd.PopL5: case Osd.PopL6: PopStep(id - (int)Osd.PopL0, -1); break;
                case Osd.PopR0: case Osd.PopR1: case Osd.PopR2: case Osd.PopR3: case Osd.PopR4: case Osd.PopR5: case Osd.PopR6: PopStep(id - (int)Osd.PopR0, +1); break;
            }
        }

        // ---------------------------------------------------------------- AI panel (2D videos): model, resolution, buffer, depth, pop-out, edges
        private bool _popup, _popDirty = true;
        private IntPtr _popTex, _popSrv;
        private const int PopW = 1024, PopH = 880;   // per half; the texture is PopW × 2·PopH
        private const float ListRow = 0.052f, ListHx = 0.16f;
        private bool _modelList; private string _popModelId;
        private const float PopHx = 0.2f, PopHy = 0.172f, PopCy = RowY - 0.06f - PopHy;
        private static readonly float[] Smoothings = { 0, 1.5f, 3, 5 };
        private static readonly string[] SmoothingNames = { "Off", "Low", "Medium", "High" };
        private static float PopRowY(int i) => PopCy - PopHy + 0.032f + i * 0.047f;
        private static readonly int[] Heights = { 294, 392, 518 };
        private static readonly double[] Buffers = { 0, 0.5, 1, 2 };
        private static readonly string[] PopLabels = { "Depth model", "Resolution", "Buffer", "3D depth", "Pop-out", "Edge protection", "Smoothing" };
        private bool InPopup(float x, float y)
        {
            float A = EyeDisplayAspect(), S = _uiScale, cy = 1 - (1 - PopCy) * S;
            bool panel = Math.Abs(x - (A - 0.25f * S)) <= PopHx * S && Math.Abs(y - cy) <= PopHy * S;
            return _popup && (panel || _modelList);
        }

        private List<DepthModelInfo> PopModels => (_opt.Models ?? new List<DepthModelInfo>()).Where(m => m.Available).ToList();

        private string PopValue(int i) => i switch
        {
            0 => _opt.Model?.Name ?? "—",
            1 => _opt.DynamicHeight + (_opt.DynamicHeight <= 294 ? " (fast)" : _opt.DynamicHeight >= 518 ? " (detailed)" : ""),
            2 => _opt.DepthBuffer <= 0 ? "Off" : _opt.DepthBuffer.ToString("0.#") + " s",
            3 => (int)Math.Round(Settings.Strength / MaxStrength * 100) + " %",
            4 => (int)Math.Round((1 - Settings.Convergence) * 100) + " %",
            5 => Settings.EdgeProtect ? "On" : "Off",
            _ => SmoothingNames[SmoothIndex],
        };
        private int SmoothIndex { get { int k = 0; for (int i = 0; i < Smoothings.Length; i++) if (Math.Abs(Smoothings[i] - Settings.DepthSmoothing) < Math.Abs(Smoothings[k] - Settings.DepthSmoothing)) k = i; return k; } }

        private void PopStep(int row, int dir)
        {
            switch (row)
            {
                case 0: { var ms = PopModels; if (ms.Count == 0) break; int k = Math.Max(0, ms.FindIndex(m => m.Id == _opt.Model?.Id)); var m2 = ms[(k + dir + ms.Count) % ms.Count]; SetDepthModel(m2, _opt.DynamicHeight); _popModelName = m2.Name; break; }
                case 1: { int k = Array.IndexOf(Heights, _opt.DynamicHeight); if (k < 0) k = 0; k = Math.Clamp(k + dir, 0, Heights.Length - 1); SetDepthModel(_opt.Model, Heights[k]); _popHeight = Heights[k]; break; }
                case 2: { int k = Array.IndexOf(Buffers, _opt.DepthBuffer); if (k < 0) k = 0; k = Math.Clamp(k + dir, 0, Buffers.Length - 1); SetDepthBuffer(Buffers[k]); _popBuffer = Buffers[k]; break; }
                case 3: Settings.Strength = Math.Clamp(Settings.Strength + dir * MaxStrength * 0.1f, 0, MaxStrength); break;
                case 4: Settings.Convergence = Math.Clamp(Settings.Convergence - dir * 0.1f, 0, 1); break;
                case 5: Settings.EdgeProtect = !Settings.EdgeProtect; break;
                case 6: Settings.DepthSmoothing = Smoothings[Math.Clamp(SmoothIndex + dir, 0, Smoothings.Length - 1)]; break;
            }
            _popDirty = true;
            RaiseDepthChanged();
        }
        // values requested but not applied yet (the AI restarts in the background): shown at once in the panel
        private string _popModelName; private int _popHeight; private double _popBuffer = -1;

        private void RenderPopup()
        {
            if (_popTex == IntPtr.Zero)
            {
                _popTex = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = PopW, Height = PopH * 2, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_SHADER_RESOURCE });
                _popSrv = D3D.CreateSRV(_dev, _popTex);
            }
            float unit = PopW / (2 * PopHx); // canvas pixels per eye unit
            var px = Gdi.Render(PopW, PopH * 2, dc =>
            {
                var lf = Gdi.Font(40, 600, Gdi.Body); var vf = Gdi.Font(40, 700, Gdi.Body);
                for (int i = 0; i < 7; i++)
                {
                    int cy = (int)((PopRowY(i) - (PopCy - PopHy)) * unit);
                    Gdi.Select(dc, lf); Gdi.Text(dc, PopLabels[i], 40, cy - 32, 380, 64, 0x24);
                    string v = i == 0 && _popModelName != null && _popModelName != _opt.Model?.Name ? _popModelName + " (loading)"
                             : i == 1 && _popHeight > 0 && _popHeight != _opt.DynamicHeight ? _popHeight + " …" : PopValue(i);
                    int vx = (int)((0.2f + 0.07f) * unit);
                    Gdi.Select(dc, vf);
                    if (i == 0) Gdi.Text(dc, v + "  ▾", vx - 270, cy - 32, 540, 64, 0x25 | 0x8000); // dropdown
                    else Gdi.Text(dc, v, vx - 180, cy - 32, 360, 64, 0x25 | 0x8000);
                }
                // model list (bottom half): rows of ListRow units on a canvas 0.24 units wide
                float lu = PopW / (2 * ListHx); var ms = PopModels; var big = Gdi.Font(56, 700, Gdi.Body); var med = Gdi.Font(56, 500, Gdi.Body);
                for (int k = 0; k < Math.Min(5, ms.Count); k++)
                {
                    int cy = PopH + (int)((k + 0.5f) * ListRow * lu);
                    Gdi.Select(dc, ms[k].Id == (_popModelId ?? _opt.Model?.Id) ? big : med);
                    Gdi.Text(dc, ms[k].Name, 44, cy - 44, PopW - 88, 88, 0x24 | 0x8000);
                }
                Gdi.Delete(big); Gdi.Delete(med);
                Gdi.Delete(lf); Gdi.Delete(vf);
            });
            fixed (byte* p2 = px) D3D.UpdateSubresource(_ctx, _popTex, p2, PopW * 4);
        }

        private void ToggleSubtitles()
        {
            if (!HasSubtitles) { PlayerActivity("No subtitles: drop an .srt / .vtt file here, or download them in OdySee Hub"); return; }
            _subsOn = !_subsOn; PlayerActivity(_subsOn ? "Subtitles on" : "Subtitles off");
        }

        private void DrawOsd(IntPtr rtv)
        {
            if (_psOsd == IntPtr.Zero || _items.TrueForAll(e => e.Alpha < 0.004f)) return;
            if (D3D.Map(_ctx, _osdCb, D3D.MAP_WRITE_DISCARD, 0, out var m) < 0) return;
            float* p = (float*)m.pData;
            bool halves = Settings.Output == StereoOutput.SideBySide;
            int n = Math.Min(MaxItems, _items.Count);
            p[0] = EyeDisplayAspect(); p[1] = 1f / Math.Max(1, _outH); p[2] = halves ? 0 : 1; p[3] = 0;
            bool cursor = _woven && _inside && _osdAlpha > 0.02f;
            p[4] = n; p[5] = 0; p[6] = cursor ? 1 : 0; p[7] = _hoverId >= 0 ? 0.0035f : 0.0005f;   // cursor just in front of what it points at
            p[8] = _mx; p[9] = _my; p[10] = 0.024f * _uiScale; p[11] = _osdAlpha;
            p[12] = (float)Cell / AtlasW; p[13] = (float)Cell / AtlasH; p[14] = (float)_input; p[15] = _thumbReady ? 1 : 0;
            for (int i = 0; i < n; i++)
            {
                var e = _items[i]; float h = _hover[e.Id]; float* q = p + 16 + i * 12;
                q[0] = e.Cx; q[1] = e.Cy; q[2] = e.Hx; q[3] = e.Hy;
                q[4] = e.Kind; q[5] = e.Glyph; q[6] = e.Disp + (e.Kind == 1 || e.Kind == 2 ? 0.003f * h : 0); q[7] = e.Alpha; // hovered: 0.3 % toward the viewer
                q[8] = h; q[9] = e.Value; q[10] = e.Active ? 1 : 0; q[11] = e.ShadowDisp;
            }
            D3D.Unmap(_ctx, _osdCb);
            D3D.OMSetRT(_ctx, rtv);
            D3D.RSSetViewport(_ctx, new D3D.VIEWPORT { W = Unwoven2D ? _outW * 2 : _outW, H = _outH, MaxZ = 1 });
            D3D.OMSetBlendState(_ctx, _blend);
            D3D.IASetInputLayout(_ctx, IntPtr.Zero);
            D3D.IASetTopology(_ctx, 4);
            D3D.VSSetShader(_ctx, _vs);
            D3D.PSSetShader(_ctx, _psOsd);
            D3D.PSSetSampler(_ctx, _sampler);
            D3D.PSSetCB(_ctx, _osdCb);
            D3D.PSSetSRVs(_ctx, _atlasSrv, _thumbSrv, _popSrv);
            D3D.Draw(_ctx, 3);
            D3D.PSSetSRVs(_ctx, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            D3D.OMSetBlendState(_ctx, IntPtr.Zero);
        }

        // ---------------------------------------------------------------- glyph / text atlas (GDI, grayscale antialiasing; white on black = coverage)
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
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern int GetTextFaceW(IntPtr dc, int n, char[] buf);
        [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }

        private static IntPtr Font(int px, int weight, string face) => Gdi.Font(px, weight, face == "Segoe UI" ? Gdi.Body : face, 4 /*ANTIALIASED_QUALITY*/);   // OdySee's type, as in the library

        private static IntPtr IconFont(IntPtr dc, int px)
        {
            foreach (var face in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
            {
                var f = Font(px, 400, face); var old = SelectObject(dc, f);
                var buf = new char[64]; int n = GetTextFaceW(dc, buf.Length, buf);
                SelectObject(dc, old);
                if (n > 0 && new string(buf, 0, n - 1).Equals(face, StringComparison.OrdinalIgnoreCase)) return f;
                DeleteObject(f);
            }
            return Font(px, 400, "Segoe UI Symbol");
        }

        private void RenderAtlas()
        {
            var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = AtlasW, biHeight = -AtlasH, biPlanes = 1, biBitCount = 32 };
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero), bmp = CreateDIBSection(dc, ref bi, 0, out var bits, IntPtr.Zero, 0);
            if (bmp == IntPtr.Zero) { DeleteDC(dc); return; }
            var oldBmp = SelectObject(dc, bmp);
            new Span<byte>((void*)bits, AtlasW * AtlasH * 4).Clear();
            SetBkMode(dc, 1); SetTextColor(dc, 0xFFFFFF);
            IntPtr icons = IconFont(dc, 84), bold = Font(56, 900, "Segoe UI"), text = Font(64, 700, "Segoe UI");
            var oldFont = SelectObject(dc, icons);
            string[] g = { "", "", "", "", "", "", "", "", "", null, "" };
            for (int i = 0; i < g.Length; i++)
            {
                if (g[i] == null) continue;
                var r = new D3D.RECT { Left = i * Cell, Top = 0, Right = (i + 1) * Cell, Bottom = Cell };
                DrawTextW(dc, g[i], -1, ref r, 0x25 | 0x800); // CENTER | VCENTER | SINGLELINE | NOPREFIX
            }
            SelectObject(dc, bold);
            { var r = new D3D.RECT { Left = G3D * Cell, Top = 0, Right = (G3D + 1) * Cell, Bottom = Cell }; DrawTextW(dc, "3D", -1, ref r, 0x25 | 0x800); }
            IntPtr cc = Font(46, 800, "Segoe UI"); SelectObject(dc, cc);
            { var r = new D3D.RECT { Left = GCC * Cell, Top = 0, Right = (GCC + 1) * Cell, Bottom = Cell }; DrawTextW(dc, "CC", -1, ref r, 0x25 | 0x800); }
            SelectObject(dc, bold);
            { var r = new D3D.RECT { Left = GAI * Cell, Top = 0, Right = (GAI + 1) * Cell, Bottom = Cell }; DrawTextW(dc, "AI", -1, ref r, 0x25 | 0x800); }
            // subtitle lines (rows 3 and 4, full width, centred); the measured widths size the dark boxes
            IntPtr subFont = Font(80, 700, "Segoe UI"); SelectObject(dc, subFont);
            var lines = (_subText ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            _subLines = Math.Min(2, lines.Length);
            for (int l = 0; l < _subLines; l++)
            {
                string line = l == 1 && lines.Length > 2 ? string.Join(" ", lines.Skip(1)) : lines[l];
                var m = new D3D.RECT { Right = AtlasW - 16, Bottom = Cell };
                DrawTextW(dc, line, -1, ref m, 0x400 | 0x20 | 0x800); // CALCRECT | SINGLELINE | NOPREFIX
                _subPx[l] = Math.Min(AtlasW - 16, m.Right - m.Left);
                var r = new D3D.RECT { Left = 8, Top = (3 + l) * Cell, Right = AtlasW - 8, Bottom = (4 + l) * Cell };
                DrawTextW(dc, line, -1, ref r, 0x25 | 0x800 | 0x8000);
            }
            DeleteObject(cc); DeleteObject(subFont);
            SelectObject(dc, text);
            Slot(dc, 0, _timeText, 0);
            Slot(dc, 1, _opt.Title ?? System.IO.Path.GetFileNameWithoutExtension(_opt.MediaFile ?? ""), 0);
            Slot(dc, 2, _thumbText, 0);
            Slot(dc, 3, _statusText, 1);
            SelectObject(dc, oldFont); DeleteObject(icons); DeleteObject(bold); DeleteObject(text);
            GdiFlush();
            D3D.UpdateSubresource(_ctx, _atlas, (void*)bits, AtlasW * 4);
            SelectObject(dc, oldBmp); DeleteObject(bmp); DeleteDC(dc);
        }

        private static void Slot(IntPtr dc, int i, string s, uint center)
        {
            int row = 1 + i / 2, col = i % 2;
            var r = new D3D.RECT { Left = col * 1024 + 6, Top = row * Cell, Right = (col + 1) * 1024 - 6, Bottom = (row + 1) * Cell };
            DrawTextW(dc, s ?? "", -1, ref r, center | 0x24 | 0x800 | 0x8000); // (CENTER) | VCENTER | SINGLELINE | NOPREFIX | END_ELLIPSIS
        }

        // ================================================================ 3D format detection from the picture
        private IntPtr _anaTex, _anaRtv, _anaStage;
        private const int AnaW = 192, AnaH = 108;
        private readonly List<(double sbs, double tb)> _anaScores = new();
        private double _anaNext, _anaStart = -1;
        private Task<DepthEngine> _pendingEngine;

        /// <summary>
        /// The 3D layout from pictures inside the film (a fifth, a third and half way in), read from the file beside the playback:
        /// a film's first seconds are often black, a logo or the titles. Null when they are not clear (the live frames decide then).
        /// </summary>
        private Task<StereoInput?> _probeInside;

        /// <summary>A right click on the 3D icon: the host shows the 3D modes (<see cref="Mode"/>, <see cref="RequestMode"/>).</summary>
        public event System.Action ModeMenuRequested;

        /// <summary>The 3D mode now: "Auto" while it is being detected, "2D", "SBS", "TB" or "AI" (2D turned into 3D by the depth AI).</summary>
        public string Mode => _detecting ? "Auto" : _flat ? "2D" : _input switch { StereoInput.SideBySide => "SBS", StereoInput.TopBottom => "TB", _ => "AI" };

        private volatile string _pendingMode;
        /// <summary>Asks for another 3D mode ("Auto", "2D", "SBS", "TB", "AI"); applied on the render thread with the next frame.</summary>
        public void RequestMode(string mode) => _pendingMode = mode;

        private void ApplyMode(string mode)
        {
            void ThreeD(bool on) { if (_flat == on) { _flat = !on; SetWeaving(on); try { ThreeDChanged?.Invoke(on); } catch { } } }
            switch (mode)
            {
                case "2D": ThreeD(false); _pendingToast = "2D"; return;
                case "Auto":
                    _probeInside = null; _anaScores.Clear(); _anaStart = -1; _anaNext = 0; _detecting = true; Stats.Backend = "detecting the 3D format";
                    ThreeD(true); _pendingToast = "3D format: detecting"; return;
            }
            var input = mode == "SBS" ? StereoInput.SideBySide : mode == "TB" ? StereoInput.TopBottom : StereoInput.Mono2D;
            _probeInside = null;
            if (_detecting || _input != input)
            {
                if (input == StereoInput.Mono2D && _engine != null) { _detecting = false; _input = input; _eyeAspect = EyeAspectFor(input); Stats.Backend = "depth AI"; }
                else FinishDetection(input);
            }
            ThreeD(true);
            _pendingToast = mode == "SBS" ? "Side by side (3D video)" : mode == "TB" ? "Top / bottom (3D video)" : "2D video · 3D by the depth AI";
        }

        private static StereoInput? DetectInside(string file)
        {
            var scores = new List<(double sbs, double tb)>();
            foreach (double f in new[] { 0.2, 0.35, 0.5 })
            {
                var fr = OdySee.Media.VideoFrameAt.Grab(file, f, AnaW * 2);
                if (fr == null) continue;
                var (px, w, h) = fr.Value;
                var lum = new float[AnaW * AnaH];
                for (int y = 0; y < AnaH; y++)
                    for (int x = 0; x < AnaW; x++)
                    {
                        int sx = Math.Min(w - 1, x * w / AnaW), sy = Math.Min(h - 1, y * h / AnaH), o = (sy * w + sx) * 4;
                        lum[y * AnaW + x] = (px[o + 2] + 2 * px[o + 1] + px[o]) * 0.25f;
                    }
                if (StereoDetect.Score(lum, AnaW, AnaH) is { } sc) scores.Add(sc);
            }
            if (scores.Count < 2) return null;
            return StereoDetect.Decide(scores, 10);
        }

        private void DetectStep(bool fresh)
        {
            double t = _clock.Elapsed.TotalSeconds;
            if (_anaStart < 0) { _anaStart = t; string mf = _opt.MediaFile; if (mf != null && File.Exists(mf)) _probeInside = Task.Run(() => DetectInside(mf)); }
            if (_probeInside != null)
            {
                if (!_probeInside.IsCompleted && t - _anaStart < 6) return;   // a moment: the film's inside decides
                var inside = _probeInside.Status == TaskStatus.RanToCompletion ? _probeInside.Result : null; _probeInside = null;
                if (inside != null) { FinishDetection(inside.Value); return; }
                _anaStart = t;   // not clear: the live frames from now on
            }
            if (fresh && t >= _anaNext && !(_player.IsPaused && _anaScores.Count > 0))
            {
                _anaNext = t + 0.3;
                if (_anaTex == IntPtr.Zero)
                {
                    _anaTex = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = AnaW, Height = AnaH, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_R8G8B8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_RENDER_TARGET | D3D.BIND_SHADER_RESOURCE });
                    _anaRtv = D3D.CreateRTV(_dev, _anaTex);
                    _anaStage = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = AnaW, Height = AnaH, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_R8G8B8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_STAGING, CPUAccessFlags = D3D.CPU_ACCESS_READ });
                }
                float keepBars = _barCrop; _barCrop = 0;
                SetConstants(1f / AnaW, 1f / AnaH, false, 0, 0);
                _barCrop = keepBars;
                D3D.RSSetViewport(_ctx, new D3D.VIEWPORT { W = AnaW, H = AnaH, MaxZ = 1 });
                D3D.OMSetRT(_ctx, _anaRtv);
                BindCommon(_psDown);
                D3D.Draw(_ctx, 3);
                D3D.PSSetSRVs(_ctx, IntPtr.Zero, IntPtr.Zero);
                D3D.CopyResource(_ctx, _anaStage, _anaTex);
                if (D3D.Map(_ctx, _anaStage, D3D.MAP_READ, 0, out var m) >= 0)
                {
                    var lum = new float[AnaW * AnaH];
                    for (int y = 0; y < AnaH; y++)
                    {
                        byte* row = (byte*)m.pData + y * m.RowPitch;
                        for (int x = 0; x < AnaW; x++) lum[y * AnaW + x] = (row[x * 4] + 2 * row[x * 4 + 1] + row[x * 4 + 2]) * 0.25f;
                    }
                    D3D.Unmap(_ctx, _anaStage);
                    var sc = StereoDetect.Score(lum, AnaW, AnaH);
                    if (sc != null) _anaScores.Add(sc.Value);
                }
            }
            var d = StereoDetect.Decide(_anaScores, t - _anaStart);
            if (d != null) FinishDetection(d.Value);
        }

        private void FinishDetection(StereoInput input)
        {
            _detecting = false; _input = input;
            float before = _eyeAspect; _eyeAspect = EyeAspectFor(input);
            // the window was sized for the whole frame (e.g. 32:9 full SBS): fit it to one eye's picture
            if (!_full && Math.Abs(before - _eyeAspect) > 0.05f)
            {
                var wr = WindowRectOn(MonitorRect(MonitorFromWindow(_hwnd, 2)));
                SetWindowPos(_hwnd, IntPtr.Zero, wr.Left, wr.Top, wr.Right - wr.Left, wr.Bottom - wr.Top, 0x4 /*NOZORDER*/);
                _windowRect = wr;
            }
            string msg;
            if (input == StereoInput.Mono2D)
            {
                if (_opt.Model != null) { _pendingEngine = Task.Run(NewEngine); Stats.Backend = "starting the depth AI"; msg = "2D video  ·  3D by the depth AI"; }
                else { Stats.Backend = "2D (no depth model)"; msg = "2D video  ·  no depth model: plays in 2D"; }
            }
            else { Stats.Backend = "stereo input (no depth model)"; msg = input == StereoInput.SideBySide ? "Side-by-side 3D video detected" : "Top / bottom 3D video detected"; }
            _pendingToast = msg;
            try { InputDetected?.Invoke(input); } catch { }
        }

        private void AdoptEngine()
        {
            var task = _pendingEngine; _pendingEngine = null;
            if (task.Status != TaskStatus.RanToCompletion) { _pendingToast = "Depth AI failed: " + task.Exception?.GetBaseException().Message; Stats.Backend = "2D (depth AI failed)"; return; }
            SwapEngine(task.Result);
            _pendingToast = "Depth AI: " + _opt.Model?.Name + " · " + _opt.DynamicHeight + " lines";
            _popModelName = null; _popModelId = null; _popHeight = 0; _popDirty = true;
            RaiseDepthChanged();
        }
    }

    /// <summary>
    /// Finds the 3D layout of a video frame: the two halves of a stereo frame show the same scene (shifted by the disparity),
    /// a 2D frame's halves do not. Works on a high-passed luminance image (no brightness or gradient bias) with normalised
    /// cross-correlation over small horizontal shifts.
    /// </summary>
    public static class StereoDetect
    {
        /// <summary>Correlation of left/right halves (sbs) and top/bottom halves (tb), or null for a frame without detail (black, fades).</summary>
        public static (double sbs, double tb)? Score(float[] lum, int w, int h)
        {
            var hp = new float[w * h]; double energy = 0; int n = 0;
            for (int y = 1; y < h - 1; y++)
                for (int x = 1; x < w - 1; x++)
                {
                    float s = 0;
                    for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) s += lum[(y + dy) * w + x + dx];
                    float v = lum[y * w + x] - s / 9; hp[y * w + x] = v; energy += v * v; n++;
                }
            if (energy / Math.Max(1, n) < 2.0) return null;
            double sbs = BestNcc(hp, w, 0, 0, w / 2, 0, w / 2, h);
            double tb = BestNcc(hp, w, 0, 0, 0, h / 2, w, h / 2);
            return (sbs, tb);
        }

        private static double BestNcc(float[] a, int w, int ax, int ay, int bx, int by, int rw, int rh)
        {
            double best = -1; const int maxShift = 6, margin = 8;
            for (int d = -maxShift; d <= maxShift; d++)
            {
                double sab = 0, saa = 0, sbb = 0;
                for (int y = 2; y < rh - 2; y++)
                    for (int x = margin; x < rw - margin; x++)
                    {
                        double p = a[(ay + y) * w + ax + x], q = a[(by + y) * w + bx + x + d];
                        sab += p * q; saa += p * p; sbb += q * q;
                    }
                double ncc = sab / Math.Sqrt(Math.Max(1e-9, saa * sbb));
                if (ncc > best) best = ncc;
            }
            return best;
        }

        /// <summary>Decides after 4 frames with detail (or 4 s): the median correlation must be clear. Waits up to 8 s through dark openings.</summary>
        public static StereoInput? Decide(IReadOnlyList<(double sbs, double tb)> s, double elapsed)
        {
            if (s.Count < 4 && elapsed < 4) return null;
            if (s.Count == 0) return elapsed > 8 ? StereoInput.Mono2D : null;
            static double Median(IEnumerable<double> v) { var a = v.OrderBy(x => x).ToArray(); return a[a.Length / 2]; }
            double ms = Median(s.Select(x => x.sbs)), mt = Median(s.Select(x => x.tb));
            if (ms > 0.5 && ms > mt + 0.2) return StereoInput.SideBySide;
            if (mt > 0.5 && mt > ms + 0.2) return StereoInput.TopBottom;
            return StereoInput.Mono2D;
        }
    }
}
