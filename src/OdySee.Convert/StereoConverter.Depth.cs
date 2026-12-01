using OdySee.Convert.Native;

namespace OdySee.Convert
{
    /// <summary>The player's depth AI settings, reported when the viewer changes them in the player (the hub saves them).</summary>
    public sealed class PlayerDepthState
    {
        public string ModelId; public int Height; public double Buffer; public float Strength, Convergence, Smoothing; public bool EdgeProtect;
    }

    /// <summary>
    /// Player depth AI at run time: switching model and resolution while the video plays, and the read-ahead buffer. With the buffer on,
    /// a second, silent decoder runs <see cref="ConverterOptions.DepthBuffer"/> seconds ahead of the picture; the depth AI works on its
    /// frames and stores each depth map with the frame's time in a ring. The shown frame then uses the depth map whose time is nearest
    /// to its own, so depth no longer lags behind motion (no tearing at moving edges), and the sound stays in sync.
    /// </summary>
    public sealed unsafe partial class StereoConverter
    {
        public event Action<PlayerDepthState> DepthChanged;
        public PlayerDepthState DepthState => new PlayerDepthState
        {
            ModelId = _opt.Model?.Id, Height = _opt.DynamicHeight, Buffer = _opt.DepthBuffer,
            Strength = Settings.Strength, Convergence = Settings.Convergence, EdgeProtect = Settings.EdgeProtect, Smoothing = Settings.DepthSmoothing,
        };
        private void RaiseDepthChanged() { try { DepthChanged?.Invoke(DepthState); } catch { } }

        /// <summary>Switches the depth model and / or its resolution while playing (thread-safe; the new AI starts in the background).</summary>
        public void SetDepthModel(DepthModelInfo model, int height) { _wantModel = (model ?? _opt.Model, height > 0 ? height : _opt.DynamicHeight); }
        /// <summary>Read-ahead in seconds (0 = off), thread-safe.</summary>
        public void SetDepthBuffer(double seconds) { _wantBuffer = Math.Clamp(seconds, 0, 5); }
        private volatile object _wantModelBox; private (DepthModelInfo m, int h)? _wantModel { get => _wantModelBox as (DepthModelInfo, int)?; set => _wantModelBox = value; }
        private double _wantBuffer = -1;

        /// <summary>Applies requested model / buffer changes (render thread).</summary>
        private void ApplyDepthRequests()
        {
            if (_wantModelBox is (DepthModelInfo m, int h) && _pendingEngine == null && _input == StereoInput.Mono2D && !_detecting)
            {
                _wantModelBox = null;
                if (m != _opt.Model || h != _opt.DynamicHeight || _engine == null)
                {
                    _opt.Model = m; _opt.DynamicHeight = h;
                    _pendingEngine = Task.Run(NewEngine);
                    _pendingToast = "Depth AI: " + m?.Name + " · " + h + " lines …";
                }
            }
            var b = Interlocked.Exchange(ref _wantBuffer, -1);
            if (b >= 0 && Math.Abs(b - _opt.DepthBuffer) > 0.01)
            {
                _opt.DepthBuffer = b;
                if (b <= 0) StopAhead();
                ClearRing();
                _pendingToast = b > 0 ? $"Buffer: depth computed {b:0.#} s ahead" : "Buffer off";
            }
        }

        /// <summary>Replaces the running depth AI (model swap): stop its worker, dispose it, start the new one.</summary>
        private void SwapEngine(DepthEngine e)
        {
            if (_engine != null && _depthThread != null)
            {
                _depthStop = true; _wake.Set(); _depthThread.Join(3000); _depthStop = false;
                lock (_lock) { _inputReady = false; _depthNew = false; _workerBusy = false; }
                try { _engine.Dispose(); } catch { }
                _engine = null;
            }
            UseEngine(e);
            CreateDepthResources();
            StartDepthThread();
            ClearRing();
            if (_ahead != null && _player != null) { _ahead.Seek(_player.Position + 0.2); _aheadCheck = 0; } // the new model's depth shows within a fraction of a second
        }

        // ---------------------------------------------------------------- letterbox bars
        // Films in a 16:9 frame often carry black bars. The depth AI gives them (and the picture edge next to them) stripy depth,
        // so the model only sees the picture between the bars; the bars stay at the edge rows' depth.
        private float _barCrop; private double _barNext; private int _barCandidate = -1, _barSeen; private string _barDebug = "";

        private void LetterboxStep()
        {
            double t = _clock.Elapsed.TotalSeconds;
            if (t < _barNext) return;
            _barNext = t + 1.0;
            if (_anaTex == IntPtr.Zero)
            {
                _anaTex = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = AnaW, Height = AnaH, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_R8G8B8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_RENDER_TARGET | D3D.BIND_SHADER_RESOURCE });
                _anaRtv = D3D.CreateRTV(_dev, _anaTex);
                _anaStage = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = AnaW, Height = AnaH, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_R8G8B8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_STAGING, CPUAccessFlags = D3D.CPU_ACCESS_READ });
            }
            float keep = _barCrop; _barCrop = 0;   // the whole frame for the check
            SetConstants(1f / AnaW, 1f / AnaH, false, 0, 0);
            _barCrop = keep;
            D3D.RSSetViewport(_ctx, new D3D.VIEWPORT { W = AnaW, H = AnaH, MaxZ = 1 });
            D3D.OMSetRT(_ctx, _anaRtv);
            BindCommon(_psDown);
            D3D.Draw(_ctx, 3);
            D3D.PSSetSRVs(_ctx, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            D3D.CopyResource(_ctx, _anaStage, _anaTex);
            if (D3D.Map(_ctx, _anaStage, D3D.MAP_READ, 0, out var m) < 0) return;
            // a bar row: dark on average and nowhere bright (compression noise and logos in the bar stay below these)
            bool Bar(int y) { byte* r = (byte*)m.pData + y * m.RowPitch; int mx = 0, sum = 0, n = 0; for (int x = 4; x < AnaW - 4; x++) { int l = (r[x * 4] + 2 * r[x * 4 + 1] + r[x * 4 + 2]) >> 2; sum += l; n++; if (l > mx) mx = l; } return sum / n < 22 && mx < 60; }
            int top = 0, bot = 0;
            while (top < AnaH / 3 && Bar(top)) top++;
            while (bot < AnaH / 3 && Bar(AnaH - 1 - bot)) bot++;
            _barDebug = $"bars top {top} bottom {bot} of {AnaH} rows";
            D3D.Unmap(_ctx, _anaStage);
            if (top == AnaH / 3 && bot == AnaH / 3) return;  // black frame (fade): keep the current crop
            int bars = Math.Min(top, bot);
            bars = bars >= 3 ? bars + 1 : 0;                  // one row of margin; ignore thin dark edges
            // apply only when seen twice in a row (scene with a dark sky / floor is not a bar)
            if (bars == _barCandidate) _barSeen++; else { _barCandidate = bars; _barSeen = 1; }
            float crop = Math.Min(0.3f, bars / (float)AnaH);
            if (_barSeen >= 2 && Math.Abs(crop - _barCrop) > 0.004f)
            {
                _barCrop = crop;
                ClearRing();   // depth maps of the old crop no longer line up
                Stats.Backend = _engine?.Backend + (crop > 0 ? $" · bars {crop * 100:0}% cropped" : "");
            }
        }

        // ---------------------------------------------------------------- read-ahead decoder
        private MediaFilePlayer _ahead;
        private Task<MediaFilePlayer> _aheadTask;
        private IntPtr _aheadTex, _aheadSrv;
        private double _aheadPts = -1, _aheadCheck;
        private bool AheadActive => _player != null && _opt.DepthBuffer > 0 && _engine != null && _input == StereoInput.Mono2D && !_flat && _ahead != null;

        /// <summary>Keeps the second decoder <see cref="ConverterOptions.DepthBuffer"/> s ahead and fetches its newest frame. True when there is one.</summary>
        private bool AheadTick()
        {
            if (_wantModelBox != null || _wantBuffer >= 0) ApplyDepthRequests();
            if (_opt.DepthBuffer <= 0 || _engine == null || _input != StereoInput.Mono2D || _flat) return false;
            if (_ahead == null)
            {
                if (_aheadTask == null)
                {
                    var dev = _dev; var file = _opt.MediaFile; double start = _player.Position + 0.2; // close to the picture, then catch up
                    _aheadTask = Task.Run(() => { var a = new MediaFilePlayer(dev, file); a.Muted = true; a.Volume = 0; a.Seek(start); a.Play(); return a; });
                }
                else if (_aheadTask.IsCompleted)
                {
                    if (_aheadTask.Status == TaskStatus.RanToCompletion)
                    {
                        _ahead = _aheadTask.Result;
                        _aheadTex = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = (uint)Stats.SourceWidth, Height = (uint)Stats.SourceHeight, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_RENDER_TARGET | D3D.BIND_SHADER_RESOURCE });
                        _aheadSrv = D3D.CreateSRV(_dev, _aheadTex);
                    }
                    else { _pendingToast = "Buffer: the video cannot be opened twice, depth runs without read-ahead"; _opt.DepthBuffer = 0; }
                    _aheadTask = null;
                }
                if (_ahead == null) return false;
            }
            double t = _clock.Elapsed.TotalSeconds;
            if (t >= _aheadCheck)
            {
                _aheadCheck = t + 0.25;
                double main = _player.Position, want = main + _opt.DepthBuffer, have = _ahead.Position;
                bool paused = _player.IsPaused || _player.IsEnded;
                if (paused) { if (!_ahead.IsPaused) _ahead.Pause(); }
                else if (_ahead.IsPaused || _ahead.IsEnded) _ahead.Play();
                // fell behind the picture (seek, loop) or far ahead: restart just ahead of the picture, then catch up
                if (have < main + 0.05 || have > want + 1.5) { _ahead.Seek(Math.Min(main + 0.2, Math.Max(0, _player.Duration - 0.05))); if (have > want + 1.5 || have < main - 1) ClearRing(); have = main + 0.2; }
                // catch up at double speed until the buffer is full (the depth AI keeps up with every second frame or so)
                double rate = !paused && have < want - 0.15 ? 2.0 : 1.0;
                if (Math.Abs(_ahead.PlaybackRate - rate) > 0.01) _ahead.PlaybackRate = rate;
            }
            if (_ahead.TransferFrame(_aheadTex, Stats.SourceWidth, Stats.SourceHeight, out var pts)) { _aheadPts = pts; return true; }
            return false;
        }

        private void StopAhead()
        {
            var a = _ahead; _ahead = null;
            try { a?.Dispose(); } catch { }
            var task = _aheadTask; _aheadTask = null;
            task?.ContinueWith(x => { if (x.Status == TaskStatus.RanToCompletion) try { x.Result.Dispose(); } catch { } });
            D3D.Release(_aheadSrv); D3D.Release(_aheadTex); _aheadSrv = _aheadTex = IntPtr.Zero;
            _aheadPts = -1;
        }

        // ---------------------------------------------------------------- ring of depth maps with their frame times
        private const int RingSize = 96; // ≥ (buffer + 0.5 s) × depth rate (2 s at 30 fps = 75)
        private readonly IntPtr[] _ringTex = new IntPtr[RingSize], _ringSrv = new IntPtr[RingSize];
        private readonly double[] _ringPts = new double[RingSize];
        private int _ringNext, _ringW, _ringH;

        private void ClearRing() { for (int i = 0; i < RingSize; i++) _ringPts[i] = double.NaN; }

        private void ReleaseRing()
        {
            for (int i = 0; i < RingSize; i++) { D3D.Release(_ringSrv[i]); D3D.Release(_ringTex[i]); _ringSrv[i] = _ringTex[i] = IntPtr.Zero; _ringPts[i] = double.NaN; }
            _ringW = _ringH = 0;
        }

        private void StoreAheadDepth(float[] depth, double pts)
        {
            if (_ringW != MW || _ringH != MH)
            {
                ReleaseRing();
                for (int i = 0; i < RingSize; i++)
                {
                    _ringTex[i] = D3D.CreateTexture2D(_dev, new D3D.TEXTURE2D_DESC { Width = (uint)MW, Height = (uint)MH, MipLevels = 1, ArraySize = 1, Format = D3D.DXGI_FORMAT_R32_FLOAT, SampleCount = 1, Usage = D3D.D3D11_USAGE_DEFAULT, BindFlags = D3D.BIND_SHADER_RESOURCE });
                    _ringSrv[i] = D3D.CreateSRV(_dev, _ringTex[i]);
                }
                _ringW = MW; _ringH = MH; ClearRing();
            }
            int k = _ringNext; _ringNext = (_ringNext + 1) % RingSize;
            fixed (float* d = depth) D3D.UpdateSubresource(_ctx, _ringTex[k], d, (uint)MW * 4);
            _ringPts[k] = pts;
            // the plain depth texture follows too (fallback when nothing near the shown time is in the ring)
            fixed (float* d = depth) D3D.UpdateSubresource(_ctx, _depthTex, d, (uint)MW * 4);
        }

        /// <summary>The depth map whose frame time is nearest to <paramref name="t"/> (within 0.5 s), else the newest plain one.</summary>
        private IntPtr AheadDepthFor(double t)
        {
            // the newest map at or before t and the first after it: blended by time, depth moves smoothly between AI frames
            int before = -1, after = -1; double tb = double.MinValue, ta = double.MaxValue;
            for (int i = 0; i < RingSize; i++)
            {
                double q = _ringPts[i]; if (double.IsNaN(q)) continue;
                if (q <= t && q > tb && t - q < 0.5) { tb = q; before = i; }
                if (q > t && q < ta && q - t < 0.5) { ta = q; after = i; }
            }
            _depthUse2 = IntPtr.Zero; _depthBlend = 0;
            if (before >= 0 && after >= 0 && ta - tb < 0.4)
            {
                _depthUse2 = _ringSrv[after]; _depthBlend = (float)((t - tb) / Math.Max(1e-4, ta - tb));
                Stats.DepthInfo = $"depth for {t:0.00} s blended from {tb:0.00} / {ta:0.00} s, read-ahead at {_aheadPts:0.00} s, {_barDebug}, crop {_barCrop:0.000}";
                return _ringSrv[before];
            }
            int best = -1; double bd = 0.5;
            for (int i = 0; i < RingSize; i++)
            {
                double d = Math.Abs(_ringPts[i] - t);
                if (d < bd) { bd = d; best = i; }
            }
            int n = 0; double lo = double.MaxValue, hi = double.MinValue; for (int i = 0; i < RingSize; i++) if (!double.IsNaN(_ringPts[i])) { n++; lo = Math.Min(lo, _ringPts[i]); hi = Math.Max(hi, _ringPts[i]); }
            Stats.DepthInfo = (best >= 0 ? $"depth for {t:0.00} s from frame {_ringPts[best]:0.00} s" : $"no depth near {t:0.00} s") + $", ring {n} maps {(n > 0 ? $"{lo:0.0}..{hi:0.0} s" : "")}, read-ahead at {_aheadPts:0.00} s";
            return best >= 0 ? _ringSrv[best] : IntPtr.Zero;
        }

        /// <summary>The read-ahead frame texture goes (it is made again with the current source size on its next frame).</summary>
        private void DropAheadTexture() { D3D.Release(_aheadSrv); D3D.Release(_aheadTex); _aheadSrv = _aheadTex = IntPtr.Zero; }
    }
}
