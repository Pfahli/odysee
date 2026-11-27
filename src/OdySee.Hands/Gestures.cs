using System.Runtime.InteropServices;

namespace OdySee.Hands
{
    /// <summary>Static hand shapes recognised from the 21 landmarks.</summary>
    public enum HandPose { Unknown, Open, Fist, Point, Victory, ThumbsUp, ThumbsDown, Pinch }

    /// <summary>Gestures the recognizer emits (one-hand and two-hand).</summary>
    public enum GestureKind
    {
        SwipeLeft, SwipeRight, SwipeUp, SwipeDown,
        PalmHold, FistHold, VictoryHold, ThumbsUpHold, ThumbsDownHold,
        TwoHandZoomIn, TwoHandZoomOut, TwoHandRotateCw, TwoHandRotateCcw,
        BothPalmsHold, BothFistsHold,
    }

    public readonly struct RecognizedGesture
    {
        public readonly GestureKind Kind; public readonly double Time;
        public RecognizedGesture(GestureKind k, double t) { Kind = k; Time = t; }
        public override string ToString() => Kind.ToString();
    }

    /// <summary>
    /// Finger-state pose classifier. A finger counts as extended when its tip is clearly farther from the wrist than its
    /// middle joint (PIP); the thumb when its tip is away from the index knuckle. Scale-free (ratios), works at any distance.
    /// </summary>
    public static class HandPoseClassifier
    {
        public static float ExtendRatio = 1.15f;
        public static float ThumbOut = 0.55f;

        public static bool FingerExtended(HandLandmarks h, Joint pip, Joint tip)
        {
            float dPip = (h[pip] - h[Joint.Wrist]).Length2D, dTip = (h[tip] - h[Joint.Wrist]).Length2D;
            return dTip > dPip * ExtendRatio;
        }

        /// <summary>
        /// Thumb stretched out: straight (MCP→tip chord ≈ the bent path) and its tip away from the index knuckle.
        /// A thumb folded across the palm (fist, point, victory) is bent or stays close to the knuckles.
        /// </summary>
        public static bool ThumbExtended(HandLandmarks h)
        {
            var m = h[Joint.ThumbMcp]; var i = h[Joint.ThumbIp]; var t = h[Joint.ThumbTip];
            float path = (i - m).Length2D + (t - i).Length2D, chord = (t - m).Length2D;
            float straight = path > 1e-6f ? chord / path : 0;
            float far = (t - h[Joint.IndexMcp]).Length2D / Math.Max(1e-6f, h.Scale);
            return straight > 0.9f && far > 0.35f;
        }

        /// <summary>Thumb direction: -1 pointing up, +1 down, 0 sideways (needs a mostly vertical thumb).</summary>
        public static int ThumbVertical(HandLandmarks h)
        {
            var d = h[Joint.ThumbTip] - h[Joint.ThumbMcp];
            if (Math.Abs(d.Y) < 1.2f * Math.Abs(d.X)) return 0;
            float rel = h[Joint.ThumbTip].Y - h[Joint.IndexMcp].Y;
            if (d.Y < 0 && rel < 0) return -1;
            if (d.Y > 0 && rel > 0) return 1;
            return 0;
        }

        public static HandPose Classify(HandLandmarks h, float pinchOnRatio = 0.28f)
        {
            if (h == null || h.Scale <= 1e-6f) return HandPose.Unknown;
            bool index = FingerExtended(h, Joint.IndexPip, Joint.IndexTip), middle = FingerExtended(h, Joint.MiddlePip, Joint.MiddleTip);
            bool ring = FingerExtended(h, Joint.RingPip, Joint.RingTip), pinky = FingerExtended(h, Joint.PinkyPip, Joint.PinkyTip);
            bool thumb = ThumbExtended(h);
            // pinch: thumb and index tips together while the index is not curled into the palm (that would be a fist)
            float indexReach = (h[Joint.IndexTip] - h[Joint.Wrist]).Length2D / Math.Max(1e-6f, (h[Joint.IndexPip] - h[Joint.Wrist]).Length2D);
            if (GestureEngine.PinchRatio(h) < pinchOnRatio && indexReach > 0.95f) return HandPose.Pinch;
            int n = (index ? 1 : 0) + (middle ? 1 : 0) + (ring ? 1 : 0) + (pinky ? 1 : 0);
            if (n == 4 && thumb) return HandPose.Open;
            if (n == 0 && thumb)
            {
                int v = ThumbVertical(h); // image y grows downwards
                if (v < 0) return HandPose.ThumbsUp;
                if (v > 0) return HandPose.ThumbsDown;
            }
            if (n == 0) return HandPose.Fist;
            if (n == 1 && index) return HandPose.Point;
            if (n == 2 && index && middle) return HandPose.Victory;
            return HandPose.Unknown;
        }

        public static Vec3 PalmCenter(HandLandmarks h) =>
            (h[Joint.Wrist] + h[Joint.IndexMcp] + h[Joint.MiddleMcp] + h[Joint.PinkyMcp]) * 0.25f;
    }

    public sealed class GestureRecognizerSettings
    {
        /// <summary>Mirror x (camera faces the user): "swipe left" means the user's left.</summary>
        public bool Mirror { get; set; } = true;
        /// <summary>Open-palm travel (normalised image units) within <see cref="SwipeWindow"/> that counts as a swipe.</summary>
        public float SwipeDistance { get; set; } = 0.16f;
        public double SwipeWindow { get; set; } = 0.40;
        public double HoldTime { get; set; } = 0.80;
        public double TwoHandHoldTime { get; set; } = 1.0;
        /// <summary>Optional per-gesture hold time in seconds (overrides <see cref="HoldTime"/> / <see cref="TwoHandHoldTime"/>).</summary>
        public Dictionary<GestureKind, double> HoldTimes { get; } = new Dictionary<GestureKind, double>();
        public double HoldFor(GestureKind k) => HoldTimes.TryGetValue(k, out var s) && s > 0 ? s : k == GestureKind.BothPalmsHold || k == GestureKind.BothFistsHold ? TwoHandHoldTime : HoldTime;
        public static bool IsHold(GestureKind k) => k == GestureKind.PalmHold || k == GestureKind.FistHold || k == GestureKind.VictoryHold || k == GestureKind.ThumbsUpHold || k == GestureKind.ThumbsDownHold || k == GestureKind.BothPalmsHold || k == GestureKind.BothFistsHold;
        /// <summary>Allowed palm drift during a hold (normalised image units).</summary>
        public float HoldStillness { get; set; } = 0.05f;
        /// <summary>Distance ratio per zoom step (1.15 = 15 % farther apart → one zoom-in event).</summary>
        public float ZoomStep { get; set; } = 1.15f;
        public float RotateStepDegrees { get; set; } = 20f;
        public double Cooldown { get; set; } = 0.7;
    }

    /// <summary>
    /// Turns per-frame hands into gestures. One hand: swipes with an open palm, and holds of a still pose (fires once, then
    /// needs a different pose to re-arm). Two hands: both pinching → zoom by changing the distance, rotate by twisting
    /// (repeatable steps); both palms / both fists held. While two hands are engaged <see cref="TwoHandActive"/> is true so
    /// the single-hand pointer can stand aside.
    /// </summary>
    public sealed class GestureRecognizer
    {
        public GestureRecognizerSettings Settings { get; } = new GestureRecognizerSettings();
        public bool TwoHandActive { get; private set; }
        /// <summary>The hold gesture currently being held (not fired yet), or null. With <see cref="PendingProgress"/> 0…1 towards the hold time.</summary>
        public GestureKind? Pending { get; private set; }
        public float PendingProgress { get; private set; }
        public IReadOnlyList<HandPose> Poses => _poses;

        private readonly List<HandPose> _poses = new List<HandPose>();
        private readonly Queue<(double t, float x, float y)> _palmTrack = new Queue<(double, float, float)>();
        private readonly Dictionary<GestureKind, double> _lastFired = new Dictionary<GestureKind, double>();
        private HandPose _holdPose = HandPose.Unknown; private double _holdSince; private Vec3 _holdAt; private bool _holdFired;
        private string _twoPose; private double _twoSince; private bool _twoFired;
        private bool _zooming; private float _d0, _a0;

        public List<RecognizedGesture> Process(IReadOnlyList<HandLandmarks> hands, double t, float pinchOnRatio = 0.28f)
        {
            var events = new List<RecognizedGesture>();
            Pending = null; PendingProgress = 0;
            _poses.Clear();
            foreach (var h in hands) _poses.Add(HandPoseClassifier.Classify(h, pinchOnRatio));

            if (hands.Count >= 2) { TwoHands(hands, t, events); ResetOneHand(); return events; }
            TwoHandActive = false; _zooming = false; _twoPose = null;
            if (hands.Count == 0) { ResetOneHand(); return events; }
            OneHand(hands[0], _poses[0], t, events);
            return events;
        }

        private void ResetOneHand() { _palmTrack.Clear(); _holdPose = HandPose.Unknown; _holdFired = false; }

        private bool Fire(GestureKind k, double t, List<RecognizedGesture> ev, bool repeatable = false)
        {
            if (!repeatable && _lastFired.TryGetValue(k, out var last) && t - last < Settings.Cooldown) return false;
            _lastFired[k] = t; ev.Add(new RecognizedGesture(k, t)); return true;
        }

        private float UserX(float x) => Settings.Mirror ? 1 - x : x;

        private void OneHand(HandLandmarks h, HandPose pose, double t, List<RecognizedGesture> ev)
        {
            var c = HandPoseClassifier.PalmCenter(h);
            // --- swipes (open palm moving fast)
            if (pose == HandPose.Open)
            {
                _palmTrack.Enqueue((t, UserX(c.X), c.Y));
                while (_palmTrack.Count > 0 && t - _palmTrack.Peek().t > Settings.SwipeWindow) _palmTrack.Dequeue();
                var first = _palmTrack.Peek();
                float dx = UserX(c.X) - first.x, dy = c.Y - first.y;
                if (Math.Abs(dx) > Settings.SwipeDistance && Math.Abs(dx) > 2 * Math.Abs(dy))
                { if (Fire(dx < 0 ? GestureKind.SwipeLeft : GestureKind.SwipeRight, t, ev)) { _palmTrack.Clear(); _holdFired = true; } }
                else if (Math.Abs(dy) > Settings.SwipeDistance && Math.Abs(dy) > 2 * Math.Abs(dx))
                { if (Fire(dy < 0 ? GestureKind.SwipeUp : GestureKind.SwipeDown, t, ev)) { _palmTrack.Clear(); _holdFired = true; } }
            }
            else _palmTrack.Clear();

            // --- holds (still pose)
            if (pose != _holdPose || (c - _holdAt).Length2D > Settings.HoldStillness)
            {
                if (pose != _holdPose) _holdFired = false;
                _holdPose = pose; _holdSince = t; _holdAt = c;
                return;
            }
            GestureKind? k = pose switch
            {
                HandPose.Open => GestureKind.PalmHold,
                HandPose.Fist => GestureKind.FistHold,
                HandPose.Victory => GestureKind.VictoryHold,
                HandPose.ThumbsUp => GestureKind.ThumbsUpHold,
                HandPose.ThumbsDown => GestureKind.ThumbsDownHold,
                _ => null,
            };
            if (_holdFired || k == null) return;
            double need = Settings.HoldFor(k.Value), held = t - _holdSince;
            // an open palm only counts as "pending" once it has been still briefly (otherwise every swipe would flash it)
            if (k != GestureKind.PalmHold || held > Math.Min(0.25, need * 0.3)) { Pending = k; PendingProgress = (float)Math.Min(1, held / Math.Max(0.01, need)); }
            if (held < need) return;
            Fire(k.Value, t, ev);
            _holdFired = true;
        }

        private void TwoHands(IReadOnlyList<HandLandmarks> hands, double t, List<RecognizedGesture> ev)
        {
            // the two most confident hands, ordered left → right in the image
            var pair = hands.Select((h, i) => (h, p: _poses[i])).OrderByDescending(x => x.h.Confidence).Take(2).OrderBy(x => x.h[Joint.Wrist].X).ToArray();
            var (a, pa) = pair[0]; var (b, pb) = pair[1];
            if (pa == HandPose.Pinch && pb == HandPose.Pinch)
            {
                TwoHandActive = true; _twoPose = null;
                Vec3 Grip(HandLandmarks h) => Vec3.Lerp(h[Joint.ThumbTip], h[Joint.IndexTip], 0.5f);
                var d = Grip(b) - Grip(a);
                float dist = d.Length2D, ang = (float)(Math.Atan2(d.Y, d.X) * 180 / Math.PI);
                if (!_zooming) { _zooming = true; _d0 = dist; _a0 = ang; return; }
                if (dist > _d0 * Settings.ZoomStep) { Fire(GestureKind.TwoHandZoomIn, t, ev, true); _d0 = dist; }
                else if (dist < _d0 / Settings.ZoomStep) { Fire(GestureKind.TwoHandZoomOut, t, ev, true); _d0 = dist; }
                float da = ang - _a0; if (da > 180) da -= 360; if (da < -180) da += 360;
                if (Settings.Mirror) da = -da; // image y is down; mirrored view → positive = clockwise for the user
                if (da > Settings.RotateStepDegrees) { Fire(GestureKind.TwoHandRotateCw, t, ev, true); _a0 = ang; }
                else if (da < -Settings.RotateStepDegrees) { Fire(GestureKind.TwoHandRotateCcw, t, ev, true); _a0 = ang; }
                return;
            }
            _zooming = false;
            string both = pa == HandPose.Open && pb == HandPose.Open ? "palms" : pa == HandPose.Fist && pb == HandPose.Fist ? "fists" : null;
            TwoHandActive = both != null;
            if (both != _twoPose) { _twoPose = both; _twoSince = t; _twoFired = false; return; }
            if (both == null || _twoFired) return;
            var kind = both == "palms" ? GestureKind.BothPalmsHold : GestureKind.BothFistsHold;
            double need2 = Settings.HoldFor(kind), held2 = t - _twoSince;
            Pending = kind; PendingProgress = (float)Math.Min(1, held2 / Math.Max(0.01, need2));
            if (held2 < need2) return;
            Fire(kind, t, ev);
            _twoFired = true;
        }
    }

    // ==================================================================== actions

    public enum GestureAction
    {
        None,
        NextArrow, PreviousArrow, ArrowUp, ArrowDown, PageUp, PageDown, Space, Escape, Enter,
        PlayPause, NextTrack, PreviousTrack, VolumeUp, VolumeDown, Mute,
        ScrollUp, ScrollDown, ZoomIn, ZoomOut,
        AltTab, ShowDesktop, TaskView, BrowserBack, BrowserForward,
        Toggle3D, Toggle2Dto3D, ToggleHandCursor, ToggleAirWriting,
        /// <summary>Any key combination, e.g. "Ctrl+Shift+S", "Alt+F4", "Win+Shift+S" (argument).</summary>
        KeyCombo,
        /// <summary>Types the argument text.</summary>
        TypeText,
    }

    /// <summary>Gesture → action map with sensible defaults; serialisable as name pairs for the hub config.</summary>
    /// <summary>
    /// Gesture → action map. Each entry may carry an argument (the key combination for <see cref="GestureAction.KeyCombo"/>,
    /// the text for <see cref="GestureAction.TypeText"/>). Serialised as "Action" or "Action|argument".
    /// </summary>
    public sealed class GestureBindings
    {
        public Dictionary<GestureKind, GestureAction> Map { get; } = Defaults();
        public Dictionary<GestureKind, string> Arguments { get; } = new Dictionary<GestureKind, string>();

        public string Argument(GestureKind k) => Arguments.TryGetValue(k, out var a) ? a : null;
        public void Set(GestureKind k, GestureAction a, string argument = null)
        {
            Map[k] = a;
            if (string.IsNullOrEmpty(argument)) Arguments.Remove(k); else Arguments[k] = argument;
        }

        public static Dictionary<GestureKind, GestureAction> Defaults() => new Dictionary<GestureKind, GestureAction>
        {
            [GestureKind.SwipeLeft] = GestureAction.NextArrow,
            [GestureKind.SwipeRight] = GestureAction.PreviousArrow,
            [GestureKind.SwipeUp] = GestureAction.VolumeUp,
            [GestureKind.SwipeDown] = GestureAction.VolumeDown,
            [GestureKind.PalmHold] = GestureAction.PlayPause,
            [GestureKind.FistHold] = GestureAction.Mute,
            [GestureKind.VictoryHold] = GestureAction.Toggle3D,
            [GestureKind.ThumbsUpHold] = GestureAction.None,
            [GestureKind.ThumbsDownHold] = GestureAction.None,
            [GestureKind.TwoHandZoomIn] = GestureAction.ZoomIn,
            [GestureKind.TwoHandZoomOut] = GestureAction.ZoomOut,
            [GestureKind.TwoHandRotateCw] = GestureAction.None,
            [GestureKind.TwoHandRotateCcw] = GestureAction.None,
            [GestureKind.BothPalmsHold] = GestureAction.ShowDesktop,
            [GestureKind.BothFistsHold] = GestureAction.Toggle2Dto3D,
        };

        public GestureAction this[GestureKind k] { get => Map.TryGetValue(k, out var a) ? a : GestureAction.None; set => Map[k] = value; }

        public Dictionary<string, string> ToNames() =>
            Map.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value + (Arguments.TryGetValue(kv.Key, out var a) ? "|" + a : ""));

        public GestureBindings Clone() => FromNames(ToNames());

        public static GestureBindings FromNames(Dictionary<string, string> names)
        {
            var b = new GestureBindings();
            if (names != null)
                foreach (var kv in names)
                {
                    if (!Enum.TryParse<GestureKind>(kv.Key, out var k) || kv.Value == null) continue;
                    int bar = kv.Value.IndexOf('|');
                    string name = bar < 0 ? kv.Value : kv.Value.Substring(0, bar), arg = bar < 0 ? null : kv.Value.Substring(bar + 1);
                    if (Enum.TryParse<GestureAction>(name, out var a)) b.Set(k, a, arg);
                }
            return b;
        }

        public static string Describe(GestureKind k) => k switch
        {
            GestureKind.SwipeLeft => "Swipe left (open hand)",
            GestureKind.SwipeRight => "Swipe right (open hand)",
            GestureKind.SwipeUp => "Swipe up (open hand)",
            GestureKind.SwipeDown => "Swipe down (open hand)",
            GestureKind.PalmHold => "Open palm, hold still",
            GestureKind.FistHold => "Fist, hold",
            GestureKind.VictoryHold => "Victory ✌, hold",
            GestureKind.ThumbsUpHold => "Thumbs up, hold",
            GestureKind.ThumbsDownHold => "Thumbs down, hold",
            GestureKind.TwoHandZoomIn => "Both hands pinch, pull apart",
            GestureKind.TwoHandZoomOut => "Both hands pinch, push together",
            GestureKind.TwoHandRotateCw => "Both hands pinch, twist clockwise",
            GestureKind.TwoHandRotateCcw => "Both hands pinch, twist counter-clockwise",
            GestureKind.BothPalmsHold => "Both palms open, hold",
            GestureKind.BothFistsHold => "Both fists, hold",
            _ => k.ToString(),
        };
    }

    /// <summary>
    /// Executes actions with SendInput (keys, media keys, wheel). App actions (3D, 2D→3D, hand cursor) are raised as
    /// <see cref="AppAction"/> for the host to handle.
    /// </summary>
    public sealed class GestureActionExecutor
    {
        public event Action<GestureAction> AppAction;
        /// <summary>For tests: record instead of sending input.</summary>
        public List<string> Recorded { get; } = new List<string>();
        public bool DryRun { get; set; }

        [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)] private struct UNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public UNION u; }
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint n, INPUT[] inputs, int size);

        private const ushort VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_TAB = 0x09;

        public void Execute(GestureAction a, string argument = null)
        {
            if (a == GestureAction.None) return;
            switch (a)
            {
                case GestureAction.KeyCombo:
                    var vks = KeyCombo.Parse(argument);
                    if (vks.Length > 0) Keys(vks); else Recorded.Add("invalid combo: " + argument);
                    break;
                case GestureAction.TypeText: TypeText(argument ?? ""); break;
                case GestureAction.NextArrow: Keys(0x27); break;          // →
                case GestureAction.PreviousArrow: Keys(0x25); break;      // ←
                case GestureAction.ArrowUp: Keys(0x26); break;
                case GestureAction.ArrowDown: Keys(0x28); break;
                case GestureAction.PageUp: Keys(0x21); break;
                case GestureAction.PageDown: Keys(0x22); break;
                case GestureAction.Space: Keys(0x20); break;
                case GestureAction.Escape: Keys(0x1B); break;
                case GestureAction.Enter: Keys(0x0D); break;
                case GestureAction.PlayPause: Keys(0xB3); break;
                case GestureAction.NextTrack: Keys(0xB0); break;
                case GestureAction.PreviousTrack: Keys(0xB1); break;
                case GestureAction.VolumeUp: Keys(0xAF); break;
                case GestureAction.VolumeDown: Keys(0xAE); break;
                case GestureAction.Mute: Keys(0xAD); break;
                case GestureAction.ScrollUp: Wheel(120, false); break;
                case GestureAction.ScrollDown: Wheel(-120, false); break;
                case GestureAction.ZoomIn: Wheel(120, true); break;
                case GestureAction.ZoomOut: Wheel(-120, true); break;
                case GestureAction.AltTab: Keys(VK_MENU, VK_TAB); break;
                case GestureAction.ShowDesktop: Keys(VK_LWIN, 0x44); break; // Win+D
                case GestureAction.TaskView: Keys(VK_LWIN, VK_TAB); break;
                case GestureAction.BrowserBack: Keys(0xA6); break;
                case GestureAction.BrowserForward: Keys(0xA7); break;
                default: Recorded.Add("app:" + a); AppAction?.Invoke(a); break;
            }
        }

        /// <summary>Types text with Unicode key events (any language, independent of the keyboard layout).</summary>
        public void TypeText(string text)
        {
            Recorded.Add("text:" + text);
            if (DryRun || string.IsNullOrEmpty(text)) return;
            var list = new List<INPUT>();
            foreach (char ch in text)
            {
                if (ch == (char)10) { list.Add(Key(0x0D, false)); list.Add(Key(0x0D, true)); continue; }
                list.Add(new INPUT { type = 1, u = new UNION { ki = new KEYBDINPUT { wScan = ch, dwFlags = 0x0004 } } });          // KEYEVENTF_UNICODE
                list.Add(new INPUT { type = 1, u = new UNION { ki = new KEYBDINPUT { wScan = ch, dwFlags = 0x0004 | 0x0002 } } });
            }
            SendInput((uint)list.Count, list.ToArray(), Marshal.SizeOf<INPUT>());
        }

        /// <summary>Presses the keys in order (modifiers first) and releases them in reverse.</summary>
        private void Keys(params ushort[] vks)
        {
            Recorded.Add("keys:" + string.Join("+", vks.Select(v => "0x" + v.ToString("X2"))));
            if (DryRun) return;
            var list = new List<INPUT>();
            foreach (var vk in vks) list.Add(Key(vk, false));
            for (int i = vks.Length - 1; i >= 0; i--) list.Add(Key(vks[i], true));
            SendInput((uint)list.Count, list.ToArray(), Marshal.SizeOf<INPUT>());
        }

        private static INPUT Key(ushort vk, bool up)
        {
            bool ext = vk >= 0x21 && vk <= 0x28 || vk == VK_LWIN || vk >= 0xA6 && vk <= 0xB7; // extended keys (arrows, page, win, media)
            return new INPUT { type = 1, u = new UNION { ki = new KEYBDINPUT { wVk = vk, dwFlags = (up ? 2u : 0u) | (ext ? 1u : 0u) } } };
        }

        private void Wheel(int delta, bool ctrl)
        {
            Recorded.Add((ctrl ? "ctrl+" : "") + "wheel:" + delta);
            if (DryRun) return;
            var list = new List<INPUT>();
            if (ctrl) list.Add(Key(VK_CONTROL, false));
            list.Add(new INPUT { type = 0, u = new UNION { mi = new MOUSEINPUT { mouseData = unchecked((uint)delta), dwFlags = 0x0800 } } });
            if (ctrl) list.Add(Key(VK_CONTROL, true));
            SendInput((uint)list.Count, list.ToArray(), Marshal.SizeOf<INPUT>());
        }
    }
}
