namespace OdySee.Hands
{
    /// <summary>1€ filter (Casiez et al. 2012): low jitter at rest, low lag when moving fast. The standard for VR/hand pointers.</summary>
    public sealed class OneEuroFilter
    {
        public double MinCutoff, Beta, DCutoff;
        private double _x, _dx, _t; private bool _init;
        public OneEuroFilter(double minCutoff = 1.0, double beta = 0.01, double dCutoff = 1.0) { MinCutoff = minCutoff; Beta = beta; DCutoff = dCutoff; }
        private static double Alpha(double cutoff, double dt) { double tau = 1.0 / (2 * Math.PI * cutoff); return 1.0 / (1.0 + tau / dt); }
        public double Filter(double x, double t)
        {
            if (!_init) { _init = true; _x = x; _dx = 0; _t = t; return x; }
            double dt = Math.Max(1e-4, t - _t); _t = t;
            double dx = (x - _x) / dt;
            _dx += Alpha(DCutoff, dt) * (dx - _dx);
            double cutoff = MinCutoff + Beta * Math.Abs(_dx);
            _x += Alpha(cutoff, dt) * (x - _x);
            return _x;
        }
        public void Reset() => _init = false;
    }

    public enum PointerMode { Absolute, Relative }
    public enum HandPreference { Any, Left, Right }

    /// <summary>Tunables for the Quest-style pointer. Defaults are starting points; tune them on the real camera.</summary>
    public sealed class GestureSettings
    {
        /// <summary>Pinch starts below this thumb–index distance (relative to hand size) and ends above <see cref="PinchOffRatio"/>.</summary>
        public float PinchOnRatio { get; set; } = 0.28f;
        public float PinchOffRatio { get; set; } = 0.42f;
        /// <summary>Hand must be seen this long before it controls the cursor (avoids grabbing the cursor when a hand flashes by).</summary>
        public double ActivateDelay { get; set; } = 0.25;
        /// <summary>Hand may vanish this long (tracking dropouts) before the pointer is released.</summary>
        public double LoseDelay { get; set; } = 0.30;
        /// <summary>Cursor is frozen this long after a pinch starts, so the click lands where you aimed.</summary>
        public double ClickFreeze { get; set; } = 0.15;
        /// <summary>On pinch start the cursor snaps back to where it was this long ago (finger closing moves the hand slightly).</summary>
        public double PinchRewind { get; set; } = 0.08;
        public PointerMode Mode { get; set; } = PointerMode.Absolute;
        /// <summary>Part of the camera image (normalised) that maps onto the whole screen in absolute mode.</summary>
        public float RegionX { get; set; } = 0.20f;
        public float RegionY { get; set; } = 0.15f;
        public float RegionW { get; set; } = 0.60f;
        public float RegionH { get; set; } = 0.55f;
        /// <summary>The camera faces the user, so image-left is the user's right: mirror X by default.</summary>
        public bool Mirror { get; set; } = true;
        public float RelativeGain { get; set; } = 2.5f;
        public HandPreference Hand { get; set; } = HandPreference.Any;
        public float MinConfidence { get; set; } = 0.5f;
        public double FilterMinCutoff { get; set; } = 1.2;
        public double FilterBeta { get; set; } = 0.015;
    }

    public enum PointerState { NoHand, Arming, Pointing, Pinching }
    public enum GestureEventKind { Move, Down, Up }

    public readonly struct GestureEvent
    {
        public readonly GestureEventKind Kind; public readonly double X, Y;
        public GestureEvent(GestureEventKind k, double x, double y) { Kind = k; X = x; Y = y; }
        public override string ToString() => Kind + $" ({X:0},{Y:0})";
    }

    /// <summary>Result of one processed camera frame.</summary>
    public sealed class GestureFrame
    {
        public PointerState State;
        public double CursorX, CursorY;
        public float PinchRatio = float.NaN;
        public HandLandmarks Hand;
        public List<GestureEvent> Events = new List<GestureEvent>();
    }

    /// <summary>
    /// Quest-style hand pointer. Aim: the point between the index and thumb knuckles (stable while pinching) drives the cursor.
    /// Click: index and thumb tips touch (pinch = button down, release = button up, so a held pinch drags).
    /// Screen coordinates are virtual-desktop pixels.
    /// </summary>
    public sealed class GestureEngine
    {
        public GestureSettings Settings { get; }
        public double ScreenLeft, ScreenTop, ScreenWidth, ScreenHeight;

        private readonly OneEuroFilter _fx, _fy;
        private PointerState _state = PointerState.NoHand;
        private double _firstSeen = -1, _lastSeen = -1, _pinchStart;
        private double _cx, _cy, _frozenX, _frozenY;
        private double _relLastU = double.NaN, _relLastV;
        private readonly Queue<(double t, double x, double y)> _history = new Queue<(double, double, double)>();

        public PointerState State => _state;

        public GestureEngine(GestureSettings settings, double screenLeft, double screenTop, double screenWidth, double screenHeight)
        {
            Settings = settings ?? new GestureSettings();
            ScreenLeft = screenLeft; ScreenTop = screenTop; ScreenWidth = screenWidth; ScreenHeight = screenHeight;
            _fx = new OneEuroFilter(Settings.FilterMinCutoff, Settings.FilterBeta);
            _fy = new OneEuroFilter(Settings.FilterMinCutoff, Settings.FilterBeta);
            _cx = screenLeft + screenWidth / 2; _cy = screenTop + screenHeight / 2;
        }

        /// <summary>Chooses the hand that controls the pointer from all detections of a frame.</summary>
        public HandLandmarks Select(IReadOnlyList<HandLandmarks> hands)
        {
            HandLandmarks best = null;
            foreach (var h in hands)
            {
                if (h.Confidence < Settings.MinConfidence) continue;
                if (Settings.Hand == HandPreference.Left && h.Handedness == Handedness.Right) continue;
                if (Settings.Hand == HandPreference.Right && h.Handedness == Handedness.Left) continue;
                if (best == null || h.Scale > best.Scale) best = h; // the biggest = closest to the camera
            }
            return best;
        }

        public static float PinchRatio(HandLandmarks h)
        {
            float s = h.Scale; if (s <= 1e-6f) return float.NaN;
            return (h[Joint.ThumbTip] - h[Joint.IndexTip]).Length2D / s;
        }

        public static Vec3 AimPoint(HandLandmarks h) => Vec3.Lerp(h[Joint.IndexMcp], h[Joint.ThumbCmc], 0.5f);

        /// <summary>Processes one frame's detections (may be empty) at time <paramref name="t"/> seconds.</summary>
        public GestureFrame Process(IReadOnlyList<HandLandmarks> hands, double t)
        {
            var f = new GestureFrame();
            var hand = hands == null ? null : Select(hands);
            f.Hand = hand;

            if (hand == null)
            {
                if (_state != PointerState.NoHand && t - _lastSeen > Settings.LoseDelay)
                {
                    if (_state == PointerState.Pinching) f.Events.Add(new GestureEvent(GestureEventKind.Up, _cx, _cy)); // never leave the button stuck
                    ResetTracking();
                }
                f.State = _state; f.CursorX = _cx; f.CursorY = _cy;
                return f;
            }

            _lastSeen = t;
            if (_state == PointerState.NoHand) { _state = PointerState.Arming; _firstSeen = t; }
            if (_state == PointerState.Arming && t - _firstSeen < Settings.ActivateDelay) { f.State = _state; f.CursorX = _cx; f.CursorY = _cy; return f; }
            if (_state == PointerState.Arming) _state = PointerState.Pointing;

            // ---- aim → cursor
            var p = AimPoint(hand);
            double u = p.X, v = p.Y;
            if (Settings.Mirror) u = 1 - u;
            double tx, ty;
            if (Settings.Mode == PointerMode.Absolute)
            {
                double rx = Settings.Mirror ? 1 - Settings.RegionX - Settings.RegionW : Settings.RegionX;
                double nu = Math.Clamp((u - rx) / Settings.RegionW, 0, 1);
                double nv = Math.Clamp((v - Settings.RegionY) / Settings.RegionH, 0, 1);
                tx = ScreenLeft + nu * ScreenWidth; ty = ScreenTop + nv * ScreenHeight;
            }
            else
            {
                if (double.IsNaN(_relLastU)) { _relLastU = u; _relLastV = v; }
                tx = _cx + (u - _relLastU) * ScreenWidth * Settings.RelativeGain;
                ty = _cy + (v - _relLastV) * ScreenHeight * Settings.RelativeGain;
                _relLastU = u; _relLastV = v;
            }
            double sx = _fx.Filter(tx, t), sy = _fy.Filter(ty, t);
            sx = Math.Clamp(sx, ScreenLeft, ScreenLeft + ScreenWidth - 1);
            sy = Math.Clamp(sy, ScreenTop, ScreenTop + ScreenHeight - 1);

            _history.Enqueue((t, sx, sy));
            while (_history.Count > 0 && t - _history.Peek().t > 0.5) _history.Dequeue();

            // ---- pinch state machine (hysteresis)
            float ratio = PinchRatio(hand);
            f.PinchRatio = ratio;
            if (_state == PointerState.Pointing && ratio < Settings.PinchOnRatio)
            {
                _state = PointerState.Pinching; _pinchStart = t;
                (_frozenX, _frozenY) = Rewind(t - Settings.PinchRewind, sx, sy);
                _cx = _frozenX; _cy = _frozenY;
                f.Events.Add(new GestureEvent(GestureEventKind.Move, _cx, _cy));
                f.Events.Add(new GestureEvent(GestureEventKind.Down, _cx, _cy));
            }
            else if (_state == PointerState.Pinching && ratio > Settings.PinchOffRatio)
            {
                _state = PointerState.Pointing;
                if (t - _pinchStart < Settings.ClickFreeze) { sx = _frozenX; sy = _frozenY; } // quick tap: release exactly where it pressed
                MoveTo(f, sx, sy);
                f.Events.Add(new GestureEvent(GestureEventKind.Up, _cx, _cy));
            }
            else if (_state == PointerState.Pinching && t - _pinchStart < Settings.ClickFreeze)
            {
                // frozen: hold still so a tap is a clean click
            }
            else MoveTo(f, sx, sy);

            f.State = _state; f.CursorX = _cx; f.CursorY = _cy;
            return f;
        }

        private void MoveTo(GestureFrame f, double x, double y)
        {
            if (Math.Abs(x - _cx) < 0.5 && Math.Abs(y - _cy) < 0.5) return;
            _cx = x; _cy = y;
            f.Events.Add(new GestureEvent(GestureEventKind.Move, x, y));
        }

        private (double, double) Rewind(double target, double fx, double fy)
        {
            (double, double) best = (fx, fy);
            foreach (var h in _history) { if (h.t <= target) best = (h.x, h.y); else break; }
            return best;
        }

        private void ResetTracking()
        {
            _state = PointerState.NoHand; _firstSeen = -1;
            _fx.Reset(); _fy.Reset(); _history.Clear(); _relLastU = double.NaN;
        }
    }
}
