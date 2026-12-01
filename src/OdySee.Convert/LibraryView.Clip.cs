using System.Diagnostics;
using OdySee.Convert.Native;

namespace OdySee.Convert
{
    /// <summary>
    /// Background clip: when the focus rests on a video for a moment, the video itself plays silently behind the title, from a
    /// random point 5 to 10 minutes in (a third in for shorter files), fading in over the still backdrop. Side-by-side and
    /// top / bottom files play in real 3D (each eye its half). One clip at a time, through the Media Foundation engine.
    /// </summary>
    public sealed unsafe partial class LibraryView
    {
        private const double ClipDelay = 1.2;                    // seconds the focus has to rest before the clip starts
        private MediaFilePlayer _clip;
        private Task<(MediaFilePlayer p, double start)> _clipTask;
        private LibraryItem _clipItem, _clipFocus;
        private double _clipFocusSince, _clipStart;
        private IntPtr _clipTex, _clipSrv;
        private int _clipW, _clipH;
        private bool _clipFrame;
        private float _clipFade;
        private readonly HashSet<string> _clipFailed = new(StringComparer.OrdinalIgnoreCase);

        private void UpdateClip(LibraryItem f, double t, float dt)
        {
            // autoplay off, or the library is covered (a settings page or the menu): no video plays behind it
            bool covered = (PageOpen && _pageItem == null) || _menuOpen;
            if (!_opt.BackgroundClips || covered)
            {
                if (_clip != null || _clipItem != null) StopClip();
                if (_clipTask != null && _clipTask.IsCompleted) { if (_clipTask.IsCompletedSuccessfully) DisposeLater(_clipTask.Result.p); _clipTask = null; }   // one that was still opening
                _clipFade = 0; _clipFocus = null;   // back on the library: the focus rests again before a clip starts
                return;
            }
            if (f != _clipFocus) { _clipFocus = f; _clipFocusSince = t; if (_clipItem != null && _clipItem != f) StopClip(); }
            // start the clip once the focus rests
            if (_clipItem == null && _clipTask == null && f?.Clip != null && t - _clipFocusSince > ClipDelay && !_clipFailed.Contains(f.Clip) && File.Exists(f.Clip))
            {
                string file = f.Clip; var dev = _dev;
                _clipItem = f;
                _clipTask = Task.Run(() =>
                {
                    var p = new MediaFilePlayer(dev, file) { Muted = true, Volume = 0 };
                    var sw = Stopwatch.StartNew();
                    while (p.Duration <= 0 && sw.Elapsed.TotalSeconds < 3) Thread.Sleep(20);
                    double d = p.Duration;
                    double start = d > 11 * 60 ? 300 + Random.Shared.NextDouble() * 300 : d * 0.3;   // 5-10 min in; shorter files: a third in
                    p.Seek(start); p.Play();
                    return (p, start);
                });
            }
            if (_clipTask != null && _clipTask.IsCompleted)
            {
                var task = _clipTask; _clipTask = null;
                if (task.IsCompletedSuccessfully && _clipItem != null && _clipItem == _clipFocus)
                {
                    (_clip, _clipStart) = task.Result;
                    _clipW = Math.Min(1920, _clip.Width); _clipH = Math.Max(1, _clip.Height * _clipW / Math.Max(1, _clip.Width));
                    _clipTex = Tex((uint)_clipW, (uint)_clipH, null, rt: true); _clipSrv = D3D.CreateSRV(_dev, _clipTex);
                    _clipFrame = false;
                }
                else
                {
                    if (task.IsCompletedSuccessfully) DisposeLater(task.Result.p);   // the focus moved on meanwhile
                    else if (_clipItem?.Clip != null) _clipFailed.Add(_clipItem.Clip);   // cannot be played here: keep the still picture
                    if (_clipItem != null && (_clipItem != _clipFocus || !task.IsCompletedSuccessfully)) _clipItem = null;
                }
            }
            if (_clip != null)
            {
                // a frame from after the seek point counts (the engine may hand out the first frame of the file before it)
                if (_clip.RefreshSize())   // the shown size settled (e.g. a full side-by-side file): the texture takes its shape
                {
                    D3D.Release(_clipSrv); D3D.Release(_clipTex);
                    _clipW = Math.Min(1920, _clip.Width); _clipH = Math.Max(1, _clip.Height * _clipW / Math.Max(1, _clip.Width));
                    _clipTex = Tex((uint)_clipW, (uint)_clipH, null, rt: true); _clipSrv = D3D.CreateSRV(_dev, _clipTex);
                }
                if (_clip.TransferFrame(_clipTex, _clipW, _clipH, out double pos) && pos >= _clipStart - 1) _clipFrame = true;
                if (_clip.IsEnded) { _clip.Seek(_clipStart); _clip.Play(); }
            }
            _clipFade = Approach(_clipFade, _clip != null && _clipFrame ? 1 : 0, 2.5f, dt);
        }

        private void StopClip()
        {
            if (_clip != null) DisposeLater(_clip);
            _clip = null; _clipItem = null; _clipFrame = false; _clipFade = 0;
            D3D.Release(_clipSrv); D3D.Release(_clipTex); _clipSrv = _clipTex = IntPtr.Zero;
        }

        private static void DisposeLater(MediaFilePlayer p) => Task.Run(() => { try { p.Pause(); p.Dispose(); } catch { } });

        /// <summary>The clip over the item's backdrop in the same rectangle (cropped to fill it); nothing while it is not playing.</summary>
        private void DrawClip(LibraryItem it, float x0, float y0, float x1, float y1, float alpha)
        {
            if (it != _clipItem || _clip == null || !_clipFrame || _clipFade < 0.01f) return;
            string fmt = it.ClipFormat;
            bool right = _side < 0;                                  // flat (side 0) and the left eye see the left / top half
            float eu0 = 0, eu1 = 1, ev0 = 0, ev1 = 1, cw = _clipW, ch = _clipH;
            if (fmt == "SBS") { eu0 = right ? 0.5f : 0; eu1 = eu0 + 0.5f; }   // half-width frames: the picture is still 16:9
            else if (fmt == "TB") { ev0 = right ? 0.5f : 0; ev1 = ev0 + 0.5f; }
            float bars = Math.Clamp(it.ClipBars, 0, 0.3f);
            // half-size 3D frames show the film at its full shape, so one eye has the frame's aspect
            ch *= 1 - 2 * bars;
            float ia = cw / ch, ra = (x1 - x0) * _A / Math.Max(1e-4f, y1 - y0);
            float u0 = 0, u1 = 1, v0 = 0, v1 = 1;
            if (ia > ra) { float w = ra / ia; u0 = 0.5f - w / 2; u1 = u0 + w; } else { float h = ia / ra; v0 = 0.5f - h / 2; v1 = v0 + h; }
            v0 = bars + v0 * (1 - 2 * bars); v1 = bars + v1 * (1 - 2 * bars);   // inside the picture, without the bars
            Quad(_clipSrv, 0, x0, y0, x1, y1, fmt == null ? -0.0025f : 0, alpha * _clipFade, 0,
                u0: eu0 + u0 * (eu1 - eu0), v0: ev0 + v0 * (ev1 - ev0), u1: eu0 + u1 * (eu1 - eu0), v1: ev0 + v1 * (ev1 - ev0));
        }
    }
}
