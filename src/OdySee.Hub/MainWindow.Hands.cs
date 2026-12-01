using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using OdySee.Hands;

namespace OdySee.HubApp
{
    /// <summary>Hand pointer on the Camera page: source selection, simulator, landmark overlay, cursor control.</summary>
    public partial class MainWindow
    {
        private const int HotkeyHandToggle = 0x0B10;
        private GestureEngine _handEngine;
        private readonly SimulatedHandSource _simSource = new SimulatedHandSource();
        private readonly SendInputCursor _realCursor = new SendInputCursor();
        private DispatcherTimer _simTimer;
        private float _simU = 0.5f, _simV = 0.45f, _simPinch;
        private bool _simInside, _simDown;
        private GestureFrame _lastGesture;
        private volatile int _handMode;          // mirrors CmbHandSource for the camera thread
        private IHandLandmarkSource _handModel;  // camera hand model (created on first use)
        private int _handBusy;
        private bool _realCursorDown;
        private double _handMs;
        private readonly System.Diagnostics.Stopwatch _handClock = System.Diagnostics.Stopwatch.StartNew();

        private static readonly (Joint a, Joint b)[] Bones =
        {
            (Joint.Wrist, Joint.ThumbCmc), (Joint.ThumbCmc, Joint.ThumbMcp), (Joint.ThumbMcp, Joint.ThumbIp), (Joint.ThumbIp, Joint.ThumbTip),
            (Joint.Wrist, Joint.IndexMcp), (Joint.IndexMcp, Joint.IndexPip), (Joint.IndexPip, Joint.IndexDip), (Joint.IndexDip, Joint.IndexTip),
            (Joint.IndexMcp, Joint.MiddleMcp), (Joint.MiddleMcp, Joint.MiddlePip), (Joint.MiddlePip, Joint.MiddleDip), (Joint.MiddleDip, Joint.MiddleTip),
            (Joint.MiddleMcp, Joint.RingMcp), (Joint.RingMcp, Joint.RingPip), (Joint.RingPip, Joint.RingDip), (Joint.RingDip, Joint.RingTip),
            (Joint.RingMcp, Joint.PinkyMcp), (Joint.Wrist, Joint.PinkyMcp), (Joint.PinkyMcp, Joint.PinkyPip), (Joint.PinkyPip, Joint.PinkyDip), (Joint.PinkyDip, Joint.PinkyTip),
        };

        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) yield break;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is T t) yield return t;
                foreach (var d in FindVisualChildren<T>(c)) yield return d;
            }
        }

        private int HandSourceIndex => CmbHandSource?.SelectedIndex ?? 0;
        private bool Mirror => ChkHandMirror?.IsChecked == true;

        private void InitHands()
        {
            var (l, t, w, h) = SendInputCursor.VirtualScreen();
            _handEngine = new GestureEngine(new GestureSettings(), l, t, w, h);
            _simTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            _simTimer.Tick += (_, __) => SimTick();
            CmbHandSource.SelectedIndex = 0;
            _hooks.SetHotkey(HotkeyHandToggle, "Ctrl+Alt+H", allowRepeat: false);
            _hooks.HotkeyIdPressed += id =>
            {
                if (id != HotkeyHandToggle) return;
                ChkHandCursor.IsChecked = !(ChkHandCursor.IsChecked == true);
                Log("hand pointer cursor control: " + (ChkHandCursor.IsChecked == true ? "ON" : "off") + " (Ctrl+Alt+H)");
            };
            HandSlider_Changed(null, null);
            ApplyMirror();
            InitGestures();
            _realCursor.Failed += err => Dispatcher.BeginInvoke(new Action(() => Log(err == -1
                ? "hand cursor: Windows blocked the cursor input (an app running as administrator is in front; run OdySee as administrator to control it)"
                : "hand cursor: SendInput failed, Win32 error " + err)));
        }

        private void HandSource_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_handEngine == null) return;
            ReleaseHandButton();
            _handMode = HandSourceIndex;
            switch (HandSourceIndex)
            {
                case 1:
                    ChkHandCursor.IsChecked = false; ChkHandCursor.IsEnabled = false; // the mouse drives the simulator: never fight it
                    TxtHandInfo.Text = Lang.T("Simulator: move the mouse over the view = hand position, hold the left button = pinch. The cyan dot on the mini screen map shows where the cursor would go.");
                    TxtCamPlaceholder.Visibility = Visibility.Collapsed;
                    _simTimer?.Start();
                    break;
                case 2:
                    _simTimer?.Stop(); ChkHandCursor.IsEnabled = true; HandOverlay.Children.Clear();
                    _ = EnsureHandModel();
                    break;
                default:
                    _simTimer?.Stop(); ChkHandCursor.IsEnabled = true; ChkHandCursor.IsChecked = false;
                    TxtHandInfo.Text = Lang.T("Point with index finger and thumb toward the camera; pinch to click, hold the pinch to drag.");
                    HandOverlay.Children.Clear(); TxtHandState.Text = Lang.T("off");
                    if (_cam == null) TxtCamPlaceholder.Visibility = Visibility.Visible;
                    break;
            }
        }

        private void HandCfg_Changed(object sender, RoutedEventArgs e)
        {
            if (_handEngine == null) return;
            _handEngine.Settings.Mirror = Mirror;
            ApplyMirror();
        }

        private void ApplyMirror()
        {
            // mirrored preview: you see yourself like in a mirror, and the overlay/simulator stay under the mouse
            ImgCamera.RenderTransformOrigin = new Point(0.5, 0.5);
            ImgCamera.RenderTransform = new ScaleTransform(Mirror ? -1 : 1, 1);
        }

        private void HandSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_handEngine == null || TxtPinchVal == null) return;
            _handEngine.Settings.PinchOnRatio = (float)SldPinch.Value;
            _handEngine.Settings.PinchOffRatio = (float)SldPinch.Value * 1.5f;
            _handEngine.Settings.FilterMinCutoff = 5.0 / SldSmooth.Value; // more smoothing = lower cutoff
            TxtPinchVal.Text = SldPinch.Value.ToString("0.00");
            TxtSmoothVal.Text = SldSmooth.Value.ToString("0.0");
        }

        // ------------------------------------------------------------- simulator input
        private Rect ViewImageRect()
        {
            double vw = HandOverlay.ActualWidth, vh = HandOverlay.ActualHeight;
            double iw = _camBmp?.PixelWidth ?? 640, ih = _camBmp?.PixelHeight ?? 480;
            if (vw <= 0 || vh <= 0) return Rect.Empty;
            double s = Math.Min(vw / iw, vh / ih);
            return new Rect((vw - iw * s) / 2, (vh - ih * s) / 2, iw * s, ih * s);
        }

        private void CamView_Mouse(object sender, MouseEventArgs e)
        {
            if (HandSourceIndex != 1) return;
            var r = ViewImageRect(); if (r.IsEmpty) return;
            var p = e.GetPosition(HandOverlay);
            float vx = (float)((p.X - r.X) / r.Width), vy = (float)((p.Y - r.Y) / r.Height);
            _simInside = vx >= 0 && vx <= 1 && vy >= 0 && vy <= 1;
            // view is mirrored → camera-space u is flipped
            _simU = Mirror ? 1 - vx : vx; _simV = vy;
            _simDown = e.LeftButton == MouseButtonState.Pressed;
        }

        private void CamView_MouseLeave(object sender, MouseEventArgs e) { _simInside = false; _simDown = false; }

        private void SimTick()
        {
            _simPinch += ((_simDown ? 1f : 0f) - _simPinch) * 0.45f; // fingers close/open over a few frames
            var hands = SimulatedHands();
            _simSource.Current = hands.FirstOrDefault();
            double t = _handClock.Elapsed.TotalSeconds;
            bool twoHand = HandleGestures(hands, t);
            var g = _handEngine.Process(twoHand ? Array.Empty<HandLandmarks>() : hands, t); // two-hand gestures pause the pointer
            ShowGesture(g);
        }

        /// <summary>Never leave the real left button held down when the hand pointer stops (source change, cursor switch off).</summary>
        private void ReleaseHandButton()
        {
            if (_lastGesture != null && _lastGesture.State == PointerState.Pinching && _realCursorDown)
                _realCursor.Apply(new GestureEvent(GestureEventKind.Up, _lastGesture.CursorX, _lastGesture.CursorY));
            _realCursorDown = false;
        }

        private async Task EnsureHandModel()
        {
#if HAS_ONNX
            if (_handModel == null)
            {
                TxtHandInfo.Text = Lang.T("Loading the hand model …");
                try { _handModel = await Task.Run(() => (IHandLandmarkSource)new OdySee.Hands.Onnx.MediaPipeHandSource()); }
                catch (Exception ex) { TxtHandInfo.Text = Lang.T("Hand model failed to load: ") + ex.Message; Log("hands: " + ex); return; }
                Log("hands: " + _handModel.Name + (_handModel.IsReady ? "" : " – " + _handModel.NotReadyReason));
            }
            TxtHandInfo.Text = !_handModel.IsReady ? _handModel.NotReadyReason
                : _cam == null ? _handModel.Name + Lang.T(" ready. Start the camera above, then point with index finger and thumb; pinch to click.")
                : _handModel.Name + Lang.T(" running. Point with index finger and thumb toward the camera; pinch to click, hold to drag.");
#else
            TxtHandInfo.Text = Lang.T("This build has no hand model (ONNX Runtime + MediaPipe models not downloaded; see docs/10-hand-tracking.md).");
            await Task.CompletedTask;
#endif
        }

        /// <summary>Camera thread: run the hand model on the newest frame (frames arriving while it is busy are skipped).</summary>
        private void OnCameraFrameForHands(OdySee.Camera.CameraFrame f)
        {
            var model = _handModel;
            if (_handMode != 2 || model == null || !model.IsReady) return;
            if (Interlocked.Exchange(ref _handBusy, 1) == 1) return;
            Task.Run(() =>
            {
                try
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var hands = model.Detect(f, _handClock.Elapsed.TotalSeconds);
                    _handMs = sw.Elapsed.TotalMilliseconds;
                    Dispatcher.BeginInvoke(new Action(() => { if (_handMode == 2) ProcessHands(hands); }), DispatcherPriority.Render);
                }
                catch (Exception ex) { Dispatcher.BeginInvoke(new Action(() => Log("hands: " + ex.Message))); }
                finally { Interlocked.Exchange(ref _handBusy, 0); }
            });
        }

        /// <summary>Feeds detected hands (camera model) into the gesture engine and, if enabled, the real cursor.</summary>
        private void ProcessHands(IReadOnlyList<HandLandmarks> hands)
        {
            // the model analyses one eye of a stereo frame: show that eye so the overlay lines up
            if (_camBmp != null && _lastFrame != null && _lastFrame.Width >= 2.4 * _lastFrame.Height && RbCamLeft.IsChecked != true) RbCamLeft.IsChecked = true;
            double now = _handClock.Elapsed.TotalSeconds;
            bool twoHand = HandleGestures(hands, now);
            var g = _handEngine.Process(twoHand ? Array.Empty<HandLandmarks>() : hands, now); // two-hand gestures pause the pointer
            TxtHandInfo.Text = $"{_handModel?.Name}: {hands.Count} hand(s), {_handMs:0} ms per frame. Pinch to click, hold to drag; Ctrl+Alt+H toggles the cursor.";
            if (ChkHandCursor.IsChecked == true)
                foreach (var ev in g.Events)
                {
                    _realCursor.Apply(ev);
                    if (ev.Kind == GestureEventKind.Down) _realCursorDown = true; else if (ev.Kind == GestureEventKind.Up) _realCursorDown = false;
                }
            else ReleaseHandButton();
            ShowGesture(g);
        }

        // ------------------------------------------------------------- overlay
        private void ShowGesture(GestureFrame g)
        {
            _lastGesture = g;
            TxtHandState.Text = g.State switch
            {
                PointerState.NoHand => Lang.T("no hand"),
                PointerState.Arming => Lang.T("hand found"),
                PointerState.Pointing => Lang.T("pointing"),
                PointerState.Pinching => "PINCH",
                _ => g.State.ToString(),
            };
            TxtHandState.Foreground = (Brush)FindResource(g.State == PointerState.Pinching ? "Accent" : g.State == PointerState.Pointing ? "AccentText" : "Muted");
            DrawOverlay(g);
        }

        private void DrawOverlay(GestureFrame g)
        {
            HandOverlay.Children.Clear();
            var r = ViewImageRect(); if (r.IsEmpty) return;
            var accent = (Brush)FindResource("Accent");
            DrawExtraHands(r, g.Hand);
            if (g.Hand != null)
            {
                Point P(Vec3 v) => new Point(r.X + (Mirror ? 1 - v.X : v.X) * r.Width, r.Y + v.Y * r.Height);
                var bone = new SolidColorBrush(Color.FromArgb(200, 0, 229, 240));
                foreach (var (a, b) in Bones)
                {
                    var p1 = P(g.Hand[a]); var p2 = P(g.Hand[b]);
                    HandOverlay.Children.Add(new Line { X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y, Stroke = bone, StrokeThickness = 2.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                }
                for (int i = 0; i < HandLandmarks.Count; i++)
                {
                    var p = P(g.Hand.Points[i]); bool tip = i == (int)Joint.ThumbTip || i == (int)Joint.IndexTip;
                    double d = tip ? 11 : 6;
                    var dot = new Ellipse { Width = d, Height = d, Fill = tip ? accent : Brushes.White };
                    Canvas.SetLeft(dot, p.X - d / 2); Canvas.SetTop(dot, p.Y - d / 2); HandOverlay.Children.Add(dot);
                }
                // aim point ring
                var aim = P(GestureEngine.AimPoint(g.Hand));
                double ring = g.State == PointerState.Pinching ? 26 : 18;
                var ringEl = new Ellipse { Width = ring, Height = ring, Stroke = accent, StrokeThickness = g.State == PointerState.Pinching ? 4 : 2, Fill = g.State == PointerState.Pinching ? new SolidColorBrush(Color.FromArgb(90, 0, 229, 240)) : Brushes.Transparent };
                Canvas.SetLeft(ringEl, aim.X - ring / 2); Canvas.SetTop(ringEl, aim.Y - ring / 2); HandOverlay.Children.Add(ringEl);
                if (!float.IsNaN(g.PinchRatio))
                {
                    var lbl = new TextBlock { Text = $"pinch {g.PinchRatio:0.00}", Foreground = accent, FontSize = 12 };
                    Canvas.SetLeft(lbl, aim.X + 16); Canvas.SetTop(lbl, aim.Y - 8); HandOverlay.Children.Add(lbl);
                }
            }
            // mini screen map (bottom-right) with the hand cursor
            double mw = 170, mh = mw * _handEngine.ScreenHeight / Math.Max(1, _handEngine.ScreenWidth);
            double mx = HandOverlay.ActualWidth - mw - 16, my = HandOverlay.ActualHeight - mh - 16;
            var map = new Rectangle { Width = mw, Height = mh, Stroke = new SolidColorBrush(Color.FromArgb(160, 154, 163, 178)), StrokeThickness = 1, Fill = new SolidColorBrush(Color.FromArgb(140, 11, 13, 17)), RadiusX = 6, RadiusY = 6 };
            Canvas.SetLeft(map, mx); Canvas.SetTop(map, my); HandOverlay.Children.Add(map);
            if (g.State == PointerState.Pointing || g.State == PointerState.Pinching)
            {
                double cx = mx + (g.CursorX - _handEngine.ScreenLeft) / _handEngine.ScreenWidth * mw;
                double cy = my + (g.CursorY - _handEngine.ScreenTop) / _handEngine.ScreenHeight * mh;
                double d = g.State == PointerState.Pinching ? 12 : 8;
                var c = new Ellipse { Width = d, Height = d, Fill = accent, Effect = (System.Windows.Media.Effects.Effect)FindResource("Glow") };
                Canvas.SetLeft(c, cx - d / 2); Canvas.SetTop(c, cy - d / 2); HandOverlay.Children.Add(c);
            }
            var cap = new TextBlock { Text = "screen", Foreground = (Brush)FindResource("Muted"), FontSize = 11 };
            Canvas.SetLeft(cap, mx + 6); Canvas.SetTop(cap, my + 3); HandOverlay.Children.Add(cap);
        }
    }
}

