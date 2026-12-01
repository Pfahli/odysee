using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OdySee.Hands;

namespace OdySee.HubApp
{
    /// <summary>
    /// Gestures page: one- and two-hand gestures on top of the hand pointer's landmark source (camera model or simulator),
    /// bound per profile to functions, key combinations or text; profiles can be linked to programs and switch automatically
    /// with the foreground app. Air-writing: write words in the air with the index finger, recognised by Windows ink.
    /// </summary>
    public partial class MainWindow
    {
        private readonly GestureRecognizer _gestures = new GestureRecognizer();
        private readonly GestureActionExecutor _gestureExec = new GestureActionExecutor();
        private List<GestureProfile> _profiles = new List<GestureProfile>();
        private GestureProfile _editProfile, _activeProfile;
        private IReadOnlyList<HandLandmarks> _lastHands = Array.Empty<HandLandmarks>();
        private readonly Dictionary<GestureKind, (ComboBox action, TextBox arg)> _bindingRows = new Dictionary<GestureKind, (ComboBox, TextBox)>();
        private readonly List<GestureAction> _actions = Enum.GetValues(typeof(GestureAction)).Cast<GestureAction>().ToList();
        private bool _gesturesInit, _profileUiBusy;
        private const int HotkeyAirWriting = 0x0B11;

        // air writing
        private readonly AirWriter _airWriter = new AirWriter();
        private WindowsInkRecognizer _ink;
        private bool AirWritingOn => ChkAirWriting?.IsChecked == true;

        // hold timing + lower-right indicator
        private GestureIndicator _indicator;
        private readonly Dictionary<GestureKind, TextBox> _holdBoxes = new Dictionary<GestureKind, TextBox>();

        private void InitGestures()
        {
            if (_gesturesInit) return;
            _gesturesInit = true;
            ChkGestures.IsChecked = _cfg.GesturesEnabled;
            ChkGestureAutoSwitch.IsChecked = _cfg.GestureAutoSwitch;
            ChkInkSpace.IsChecked = _cfg.AirWritingSpace;
            ChkGestureIndicator.IsChecked = _cfg.GestureIndicator;
            SldHoldTime.Value = _cfg.GestureHoldTime; SldHoldTime2.Value = _cfg.GestureTwoHandHoldTime;
            TxtHoldTime.Text = SldHoldTime.Value.ToString("0.0") + " s"; TxtHoldTime2.Text = SldHoldTime2.Value.ToString("0.0") + " s";
            ApplyHoldTimes();
            CmbSimPose.SelectedIndex = 0;
            LoadProfiles();
            _gestureExec.AppAction += a => Dispatcher.BeginInvoke(new Action(() =>
            {
                switch (a)
                {
                    case GestureAction.Toggle3D: _ = Toggle3DAsync("gesture"); break;
                    case GestureAction.Toggle2Dto3D: ConvStart_Click(null, null); break;
                    case GestureAction.ToggleHandCursor: ChkHandCursor.IsChecked = !(ChkHandCursor.IsChecked == true); break;
                    case GestureAction.ToggleAirWriting: ChkAirWriting.IsChecked = !AirWritingOn; break;
                }
            }));
            BuildBindingRows();
            ShowProfile(_profiles[0]);
            _activeProfile = _profiles[0];
            UpdateActiveProfileText(null);
            // air writing
            _airWriter.WordCompleted += OnWordWritten;
            _hooks.SetHotkey(HotkeyAirWriting, _cfg.AirWritingHotkey, allowRepeat: false);
            _hooks.HotkeyIdPressed += id => { if (id == HotkeyAirWriting) ChkAirWriting.IsChecked = !AirWritingOn; };
            Task.Run(() => new WindowsInkRecognizer()).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
            {
                _ink = t.Result;
                CmbInkRecognizer.ItemsSource = new[] { Lang.T("Windows default (input language)") }.Concat(_ink.Recognizers).ToList();
                CmbInkRecognizer.SelectedIndex = 0;
                TxtInkStatus.Text = _ink.IsAvailable ? Lang.T("Handwriting recognizers: ") + _ink.Status : Lang.T("Handwriting recognition unavailable: ") + _ink.Status;
            })));
        }

        // ================================================================ profiles
        private void LoadProfiles()
        {
            _profiles = _cfg.GestureProfiles.Count == 0 ? null : _cfg.GestureProfiles.Select(d => new GestureProfile
            {
                Name = d.Name ?? "Profile", Processes = d.Processes ?? new List<string>(), Bindings = GestureBindings.FromNames(d.Bindings),
            }).ToList();
            if (_profiles == null)
            {
                _profiles = GestureProfile.Starter();
                if (_cfg.GestureBindings != null) _profiles[0].Bindings = GestureBindings.FromNames(_cfg.GestureBindings); // migrate the single binding set
                SaveProfiles();
            }
            RefreshProfileList();
        }

        private void SaveProfiles()
        {
            _cfg.GestureProfiles = _profiles.Select(p => new GestureProfileDto { Name = p.Name, Processes = p.Processes.ToList(), Bindings = p.Bindings.ToNames() }).ToList();
            _cfg.Save();
        }

        private void RefreshProfileList()
        {
            _profileUiBusy = true;
            int sel = _editProfile != null ? _profiles.IndexOf(_editProfile) : 0;
            CmbGestureProfile.ItemsSource = _profiles.Select(p => p.Name + (p.Processes.Count > 0 ? "  ·  " + string.Join(", ", p.Processes) : Lang.T("  ·  default"))).ToList();
            CmbGestureProfile.SelectedIndex = Math.Max(0, sel);
            _profileUiBusy = false;
        }

        private void ShowProfile(GestureProfile p)
        {
            _editProfile = p;
            _profileUiBusy = true;
            TxtProfileName.Text = p.Name;
            TxtProfileApps.Text = string.Join(", ", p.Processes);
            foreach (var kv in _bindingRows)
            {
                kv.Value.action.SelectedIndex = _actions.IndexOf(p.Bindings[kv.Key]);
                kv.Value.arg.Text = p.Bindings.Argument(kv.Key) ?? "";
                UpdateArgBox(kv.Key);
            }
            _profileUiBusy = false;
        }

        private void GestureProfile_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_profileUiBusy || !_gesturesInit) return;
            int i = CmbGestureProfile.SelectedIndex;
            if (i >= 0 && i < _profiles.Count) ShowProfile(_profiles[i]);
        }

        private void ProfileMeta_Changed(object sender, RoutedEventArgs e)
        {
            if (_profileUiBusy || _editProfile == null) return;
            _editProfile.Name = string.IsNullOrWhiteSpace(TxtProfileName.Text) ? "Profile" : TxtProfileName.Text.Trim();
            _editProfile.Processes = TxtProfileApps.Text.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim().Replace(".exe", "")).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            SaveProfiles(); RefreshProfileList();
        }

        private void ProfileNew_Click(object sender, RoutedEventArgs e)
        {
            var p = new GestureProfile { Name = Lang.T("New profile"), Bindings = (_editProfile?.Bindings ?? new GestureBindings()).Clone() };
            _profiles.Add(p); _editProfile = p; SaveProfiles(); RefreshProfileList(); ShowProfile(p);
            TxtProfileName.Focus(); TxtProfileName.SelectAll();
        }

        private void ProfileDelete_Click(object sender, RoutedEventArgs e)
        {
            if (_editProfile == null || _profiles.Count <= 1) { Log("gestures: keep at least one profile"); return; }
            _profiles.Remove(_editProfile); _editProfile = _profiles[0]; SaveProfiles(); RefreshProfileList(); ShowProfile(_editProfile);
        }

        private void ProfileAddForeground_Click(object sender, RoutedEventArgs e)
        {
            Log("gestures: switch to the app to link within 3 s …");
            _ = Task.Delay(3000).ContinueWith(_ => Dispatcher.Invoke(() =>
            {
                var p = Win32Hooks.CurrentForegroundProcess();
                if (p == null || p == System.Diagnostics.Process.GetCurrentProcess().ProcessName) { Log("gestures: no other app in front"); return; }
                if (!_editProfile.Processes.Contains(p, StringComparer.OrdinalIgnoreCase)) _editProfile.Processes.Add(p);
                TxtProfileApps.Text = string.Join(", ", _editProfile.Processes);
                SaveProfiles(); RefreshProfileList(); Log($"gestures: profile '{_editProfile.Name}' linked to {p}");
            }));
        }

        private void GesturesReset_Click(object sender, RoutedEventArgs e)
        {
            if (_editProfile == null) return;
            _editProfile.Bindings = new GestureBindings(); SaveProfiles(); ShowProfile(_editProfile);
        }

        private void GestureAutoSwitch_Changed(object sender, RoutedEventArgs e)
        {
            if (!_gesturesInit) return;
            _cfg.GestureAutoSwitch = ChkGestureAutoSwitch.IsChecked == true; _cfg.Save();
            UpdateActiveProfileText(Win32Hooks.CurrentForegroundProcess());
        }

        /// <summary>Called on every foreground change: picks the profile linked to that app (or the default).</summary>
        private void GesturesForeground(string process)
        {
            if (!_gesturesInit || process == System.Diagnostics.Process.GetCurrentProcess().ProcessName) return;
            UpdateActiveProfileText(process);
        }

        private void UpdateActiveProfileText(string process)
        {
            var p = _cfg.GestureAutoSwitch ? GestureProfile.Select(_profiles, process) : (_editProfile ?? _profiles[0]);
            if (p != _activeProfile && p != null) Log($"gestures: profile '{p.Name}'{(process != null ? " (" + process + " in front)" : "")}");
            _activeProfile = p;
            TxtProfileActive.Text = Lang.T("Active: ") + p?.Name + (_cfg.GestureAutoSwitch ? (p != null && p.Processes.Count > 0 ? "  ·  " + string.Format(Lang.T("{0} is in front"), process) : Lang.T("  ·  default (no linked app in front)")) : Lang.T("  ·  auto-switch off (uses the profile shown below)"));
        }

        // ================================================================ binding rows
        private void BuildBindingRows()
        {
            int row = 0;
            foreach (GestureKind k in Enum.GetValues(typeof(GestureKind)))
            {
                GridGestureBindings.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var tile = GestureTile(k);
                Grid.SetRow(tile, row); GridGestureBindings.Children.Add(tile);
                var lbl = new TextBlock { Text = GestureBindings.Describe(k), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 8, 0) };
                Grid.SetRow(lbl, row); Grid.SetColumn(lbl, 1); GridGestureBindings.Children.Add(lbl);
                var cb = new ComboBox { Margin = new Thickness(0, 4, 8, 4), ItemsSource = _actions.Select(ActionLabel).ToList(), Tag = k, VerticalAlignment = VerticalAlignment.Center };
                var arg = new TextBox { Margin = new Thickness(0, 4, 0, 4), Tag = k, VerticalAlignment = VerticalAlignment.Center, ToolTip = Lang.T("Key combination (e.g. Ctrl+Shift+S, Alt+F4, Win+Shift+S) or the text to type") };
                cb.SelectionChanged += (s, e) => BindingEdited(k);
                arg.LostFocus += (s, e) => BindingEdited(k);
                arg.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) BindingEdited(k); };
                Grid.SetRow(cb, row); Grid.SetColumn(cb, 3); GridGestureBindings.Children.Add(cb);
                Grid.SetRow(arg, row); Grid.SetColumn(arg, 4); GridGestureBindings.Children.Add(arg);
                if (GestureRecognizerSettings.IsHold(k))
                {
                    var hb = new TextBox { Margin = new Thickness(0, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center, ToolTip = Lang.T("Hold time for this gesture in seconds (empty = the general hold time)"), Text = _cfg.GestureHoldTimes.TryGetValue(k.ToString(), out var hs) ? hs.ToString("0.0#") : "" };
                    hb.LostFocus += (s2, e2) => HoldBoxEdited(k);
                    hb.KeyDown += (s2, e2) => { if (e2.Key == System.Windows.Input.Key.Enter) HoldBoxEdited(k); };
                    Grid.SetRow(hb, row); Grid.SetColumn(hb, 2); GridGestureBindings.Children.Add(hb);
                    _holdBoxes[k] = hb;
                }
                _bindingRows[k] = (cb, arg); row++;
            }
        }

        private void BindingEdited(GestureKind k)
        {
            if (_profileUiBusy || _editProfile == null) return;
            var (cb, arg) = _bindingRows[k];
            var a = _actions[Math.Max(0, cb.SelectedIndex)];
            _editProfile.Bindings.Set(k, a, a == GestureAction.KeyCombo || a == GestureAction.TypeText ? arg.Text : null);
            UpdateArgBox(k);
            SaveProfiles();
        }

        private void HoldBoxEdited(GestureKind k)
        {
            var hb = _holdBoxes[k];
            string t = hb.Text.Trim().Replace(",", ".").TrimEnd('s', ' ');
            if (t.Length == 0) _cfg.GestureHoldTimes.Remove(k.ToString());
            else if (double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) && v >= 0.1 && v <= 10) _cfg.GestureHoldTimes[k.ToString()] = v;
            else { hb.Text = _cfg.GestureHoldTimes.TryGetValue(k.ToString(), out var old) ? old.ToString("0.0#") : ""; return; }
            _cfg.Save(); ApplyHoldTimes();
        }

        private void ApplyHoldTimes()
        {
            var st = _gestures.Settings;
            st.HoldTime = _cfg.GestureHoldTime; st.TwoHandHoldTime = _cfg.GestureTwoHandHoldTime;
            st.HoldTimes.Clear();
            foreach (var kv in _cfg.GestureHoldTimes) if (Enum.TryParse<GestureKind>(kv.Key, out var k)) st.HoldTimes[k] = kv.Value;
        }

        private void GestureTimingSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtHoldTime == null || TxtHoldTime2 == null) return;
            TxtHoldTime.Text = SldHoldTime.Value.ToString("0.0") + " s"; TxtHoldTime2.Text = SldHoldTime2.Value.ToString("0.0") + " s";
            if (!_gesturesInit) return;
            _cfg.GestureHoldTime = Math.Round(SldHoldTime.Value, 1); _cfg.GestureTwoHandHoldTime = Math.Round(SldHoldTime2.Value, 1);
            _cfg.Save(); ApplyHoldTimes();
        }

        private void GestureTiming_Changed(object sender, RoutedEventArgs e)
        {
            if (!_gesturesInit) return;
            _cfg.GestureIndicator = ChkGestureIndicator.IsChecked == true; _cfg.Save();
            if (!_cfg.GestureIndicator) _indicator?.Hide();
        }

        /// <summary>Updates the lower-right indicator: ring while a hold is pending, ✓ when a gesture fires.</summary>
        private void UpdateIndicator(List<RecognizedGesture> events, GestureProfile profile)
        {
            if (ChkGestureIndicator?.IsChecked != true) return;
            string ActionText(GestureKind k)
            {
                if (profile == null) return "";
                var a = profile.Bindings[k]; var arg = profile.Bindings.Argument(k);
                string what = a == GestureAction.KeyCombo ? arg : a == GestureAction.TypeText ? Lang.T("type") + " “" + arg + "”" : ActionLabel(a);
                return a == GestureAction.None ? Lang.T("not bound") : "→ " + what + (ChkGestures.IsChecked == true ? "" : Lang.T("  (actions off)"));
            }
            if (events.Count > 0)
            {
                var k = events[events.Count - 1].Kind;
                (_indicator ??= new GestureIndicator()).ShowFired(k.ToString(), () => GestureTile(k), GestureBindings.Describe(k), ActionText(k));
            }
            else if (_gestures.Pending is GestureKind p)
                (_indicator ??= new GestureIndicator()).ShowProgress(p.ToString(), () => GestureTile(p), GestureBindings.Describe(p), ActionText(p), _gestures.PendingProgress, _gestures.Settings.HoldFor(p));
        }

        private void UpdateArgBox(GestureKind k)
        {
            var (cb, arg) = _bindingRows[k];
            var a = _actions[Math.Max(0, cb.SelectedIndex)];
            arg.IsEnabled = a == GestureAction.KeyCombo || a == GestureAction.TypeText;
            arg.Opacity = arg.IsEnabled ? 1 : 0.35;
            bool bad = a == GestureAction.KeyCombo && arg.Text.Length > 0 && !KeyCombo.IsValid(arg.Text);
            arg.BorderBrush = bad ? Brushes.OrangeRed : (Brush)FindResource("CardBorder");
            if (!arg.IsEnabled) arg.Text = "";
        }

        private static string ActionLabel(GestureAction a) => a switch
        {
            GestureAction.None => "—",
            GestureAction.NextArrow => Lang.T("Next (→ key)"),
            GestureAction.PreviousArrow => Lang.T("Previous (← key)"),
            GestureAction.PlayPause => Lang.T("Play / pause (media key)"),
            GestureAction.NextTrack => Lang.T("Next track"),
            GestureAction.PreviousTrack => Lang.T("Previous track"),
            GestureAction.ZoomIn => Lang.T("Zoom in (Ctrl + wheel)"),
            GestureAction.ZoomOut => Lang.T("Zoom out (Ctrl + wheel)"),
            GestureAction.AltTab => Lang.T("Switch app (Alt+Tab)"),
            GestureAction.ShowDesktop => Lang.T("Show desktop (Win+D)"),
            GestureAction.TaskView => Lang.T("Task view (Win+Tab)"),
            GestureAction.Toggle3D => Lang.T("OdySee: 3D on/off"),
            GestureAction.Toggle2Dto3D => Lang.T("OdySee: 3D Conversion on/off"),
            GestureAction.ToggleHandCursor => Lang.T("OdySee: hand cursor on/off"),
            GestureAction.ToggleAirWriting => Lang.T("OdySee: air writing on/off"),
            GestureAction.KeyCombo => Lang.T("Key combination …"),
            GestureAction.TypeText => Lang.T("Type text …"),
            _ => System.Text.RegularExpressions.Regex.Replace(a.ToString(), "(?<=[a-z])([A-Z])", " $1"),
        };

        // ================================================================ gesture illustration tiles
        /// <summary>A small tile that shows what the gesture looks like: the hand pose(s) drawn as a skeleton plus a motion hint.</summary>
        private FrameworkElement GestureTile(GestureKind k)
        {
            const double W = 96, H = 72;
            var canvas = new Canvas { Width = W, Height = H, ClipToBounds = true };
            var border = new Border
            {
                Width = W, Height = H, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 4, 0, 4),
                Background = new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)), BorderBrush = (Brush)FindResource("CardBorder"), BorderThickness = new Thickness(1), Child = canvas,
                ToolTip = GestureBindings.Describe(k),
            };
            HandPose pose = k switch
            {
                GestureKind.FistHold or GestureKind.BothFistsHold => HandPose.Fist,
                GestureKind.VictoryHold => HandPose.Victory,
                GestureKind.ThumbsUpHold => HandPose.ThumbsUp,
                GestureKind.ThumbsDownHold => HandPose.ThumbsDown,
                GestureKind.TwoHandZoomIn or GestureKind.TwoHandZoomOut or GestureKind.TwoHandRotateCw or GestureKind.TwoHandRotateCcw => HandPose.Pinch,
                _ => HandPose.Open,
            };
            bool two = k >= GestureKind.TwoHandZoomIn;
            var accent = (Brush)FindResource("Accent");
            void DrawHand(double cx, double cy, double size, bool mirror, Brush brush)
            {
                // anatomically proportioned hand, drawn as a silhouette (palm + fingers with real widths)
                var h = HandKinematics.Create(0.5f, 0.5f, pose, 0.12f);
                HandArt.Draw(canvas, h, new Rect(cx - size / 2, cy - size / 2, size, size), mirror, edgePx: 1.0);
            }
            void Label(string text, double x, double y, double size = 16)
            {
                var t = new TextBlock { Text = text, Foreground = accent, FontSize = size, FontWeight = FontWeights.SemiBold };
                Canvas.SetLeft(t, x); Canvas.SetTop(t, y); canvas.Children.Add(t);
            }
            var handBrush = new SolidColorBrush(Color.FromArgb(230, 0, 229, 240));
            if (two)
            {
                DrawHand(25, 40, 46, true, handBrush); DrawHand(71, 40, 46, false, handBrush);
                switch (k)
                {
                    case GestureKind.TwoHandZoomIn: Label("⟵  ⟶", 18, 0, 13); break;
                    case GestureKind.TwoHandZoomOut: Label("⟶  ⟵", 18, 0, 13); break;
                    case GestureKind.TwoHandRotateCw: Label("⟳", 38, -2); break;
                    case GestureKind.TwoHandRotateCcw: Label("⟲", 38, -2); break;
                }
            }
            else if (k == GestureKind.BothPalmsHold || k == GestureKind.BothFistsHold)
            {
                DrawHand(25, 40, 46, true, handBrush); DrawHand(71, 40, 46, false, handBrush); Label("⏱", 40, 0, 12);
            }
            else
            {
                DrawHand(W / 2, H / 2 + 3, 62, false, handBrush);
                switch (k)
                {
                    case GestureKind.SwipeLeft: Label("⟵", 4, 22, 20); break;
                    case GestureKind.SwipeRight: Label("⟶", 70, 22, 20); break;
                    case GestureKind.SwipeUp: Label("↑", 78, 2, 20); break;
                    case GestureKind.SwipeDown: Label("↓", 78, 40, 20); break;
                    default: Label("⏱", 78, 2, 12); break;
                }
            }
            return border;
        }

        // ================================================================ runtime
        private void Gestures_Changed(object sender, RoutedEventArgs e)
        {
            if (!_gesturesInit) return;
            _cfg.GesturesEnabled = ChkGestures.IsChecked == true; _cfg.Save();
            TxtGestureLast.Text = _cfg.GesturesEnabled ? Lang.T("Waiting for a gesture …") : Lang.T("Gestures are off (poses are still shown).");
        }

        /// <summary>Simulator hands: the chosen pose under the mouse, optionally a mirrored second hand (for two-hand gestures).</summary>
        private IReadOnlyList<HandLandmarks> SimulatedHands()
        {
            if (!_simInside) return Array.Empty<HandLandmarks>();
            int pi = CmbSimPose?.SelectedIndex ?? 0;
            HandLandmarks Make(float u, Handedness hd)
            {
                if (pi <= 0) return SimulatedHand.Create(u, _simV + 0.05f, 0.14f, _simPinch, hd); // pointer: left button = pinch
                var pose = new[] { HandPose.Open, HandPose.Open, HandPose.Fist, HandPose.Point, HandPose.Victory, HandPose.ThumbsUp, HandPose.ThumbsDown }[pi];
                if (pose == HandPose.Open && _simDown) pose = HandPose.Pinch;
                if (pose == HandPose.Point && !_simDown) pose = HandPose.Open; // writing: button = pen down
                return SimulatedHand.CreatePose(u, _simV + 0.05f, pose, 0.14f, hd);
            }
            var a = Make(_simU, Handedness.Right);
            if (ChkSimTwoHands?.IsChecked != true) return new[] { a };
            return new[] { a, Make(1 - _simU, Handedness.Left) }; // mirrored around the image centre: moving the mouse changes the distance
        }

        /// <summary>Gestures and air-writing for this frame. Returns true if the pointer must stand aside.</summary>
        private bool HandleGestures(IReadOnlyList<HandLandmarks> hands, double t)
        {
            _lastHands = hands;
            if (!_gesturesInit) return false;
            var events = _gestures.Process(hands, t, (float)(SldPinch?.Value ?? 0.28));
            _gestures.Settings.Mirror = Mirror;
            var poses = _gestures.Poses;
            TxtGesturePoses.Text = hands.Count == 0 ? Lang.T("No hand.") : string.Join("  ·  ", poses.Select((p, i) => Lang.T("hand") + $" {i + 1}: {p}")) + (_gestures.TwoHandActive ? Lang.T("  ·  two-hand mode") : "") + (AirWritingOn ? Lang.T("  ·  ✍ writing") : "");
            var profile = _activeProfile ?? _profiles.FirstOrDefault();
            if (!AirWritingOn) UpdateIndicator(events, profile);
            foreach (var ev in events)
            {
                if (profile == null) break;
                var action = profile.Bindings[ev.Kind]; var arg = profile.Bindings.Argument(ev.Kind);
                bool run = ChkGestures.IsChecked == true && (!AirWritingOn || action == GestureAction.ToggleAirWriting);
                string what = action == GestureAction.KeyCombo ? "keys " + arg : action == GestureAction.TypeText ? $"type \"{arg}\"" : ActionLabel(action);
                TxtGestureLast.Text = $"{GestureBindings.Describe(ev.Kind)} → {what}  [{profile.Name}]{(run ? "" : AirWritingOn ? Lang.T("  (writing: actions paused)") : Lang.T("  (gestures off: not executed)"))}";
                if (run && action != GestureAction.None)
                {
                    _gestureExec.Execute(action, arg);
                    Log("gesture: " + ev.Kind + " → " + what);
                }
            }
            if (AirWritingOn)
            {
                _airWriter.Mirror = Mirror;
                _airWriter.Process(hands.Count > 0 ? hands[0] : null, poses.Count > 0 ? poses[0] : HandPose.Unknown, t);
                DrawInk();
                return true; // the pointer pauses while writing
            }
            return _gestures.TwoHandActive;
        }

        // ================================================================ air writing
        private void AirWriting_Changed(object sender, RoutedEventArgs e)
        {
            _airWriter.Clear(); DrawInk();
            TxtInkResult.Text = AirWritingOn ? Lang.T("Write with your index finger (only the index finger stretched out = pen down; open hand = pen up). Pause 1 s to finish a word.") : Lang.T("Air writing is off.");
            Log("air writing " + (AirWritingOn ? "ON" : "off"));
        }

        private void InkClear_Click(object sender, RoutedEventArgs e) { _airWriter.Clear(); DrawInk(); PnlInkAlternates.Children.Clear(); }

        private void OnWordWritten(List<List<InkPoint>> strokes)
        {
            if (_ink == null || !_ink.IsAvailable) { TxtInkResult.Text = Lang.T("No handwriting recognizer available."); return; }
            _ink.RecognizerIndex = Math.Max(0, CmbInkRecognizer.SelectedIndex) - 1;
            List<string> alts;
            try { alts = _ink.Recognize(strokes); }
            catch (Exception ex) { TxtInkResult.Text = Lang.T("Recognition failed: ") + ex.Message; return; }
            DrawInk(strokes);
            PnlInkAlternates.Children.Clear();
            if (alts.Count == 0) { TxtInkResult.Text = Lang.T("Not recognised. Try bigger, slower letters."); return; }
            string word = alts[0] + (ChkInkSpace.IsChecked == true ? " " : "");
            TxtInkResult.Text = Lang.T("Recognised: ") + $"\"{alts[0]}\"" + (ChkGestures.IsChecked == true ? Lang.T("  → typed") : Lang.T("  (enable gesture actions to type it)"));
            if (ChkGestures.IsChecked == true) _gestureExec.TypeText(word);
            Log("air writing: " + alts[0]);
            foreach (var a in alts.Skip(1).Take(4))
            {
                var b = new Button { Content = a, Style = (Style)FindResource("GhostButton"), Margin = new Thickness(0, 0, 8, 0), ToolTip = Lang.T("Replace the typed word with this one") };
                string typed = word;
                b.Click += (s, e) =>
                {
                    if (ChkGestures.IsChecked == true) { for (int i = 0; i < typed.Length; i++) _gestureExec.Execute(GestureAction.KeyCombo, "Backspace"); _gestureExec.TypeText(a + (ChkInkSpace.IsChecked == true ? " " : "")); }
                    TxtInkResult.Text = $"Replaced with \"{a}\"";
                };
                PnlInkAlternates.Children.Add(b);
            }
        }

        private void InkSpace_Changed(object sender, RoutedEventArgs e) { if (_gesturesInit) { _cfg.AirWritingSpace = ChkInkSpace.IsChecked == true; _cfg.Save(); } }

        /// <summary>Draws the current strokes (or a finished word) on the ink pad.</summary>
        private void DrawInk(List<List<InkPoint>> word = null)
        {
            if (CanvasInk == null) return;
            CanvasInk.Children.Clear();
            double w = CanvasInk.ActualWidth, h = CanvasInk.ActualHeight;
            if (w <= 0 || h <= 0) return;
            var strokes = word ?? _airWriter.Strokes.Concat(_airWriter.CurrentStroke != null ? new[] { _airWriter.CurrentStroke } : Array.Empty<List<InkPoint>>()).ToList();
            var brush = word != null ? (Brush)FindResource("AccentText") : (Brush)FindResource("Accent");
            foreach (var s in strokes)
            {
                if (s.Count < 2) continue;
                var pl = new Polyline { Stroke = brush, StrokeThickness = 3, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                foreach (var p in s) pl.Points.Add(new Point(p.X * w, p.Y * h));
                CanvasInk.Children.Add(pl);
            }
        }

        /// <summary>Draws the extra hands (two-hand gestures); the pointer hand is drawn by DrawOverlay.</summary>
        private void DrawExtraHands(Rect r, HandLandmarks pointerHand)
        {
            foreach (var h in _lastHands)
            {
                if (ReferenceEquals(h, pointerHand)) continue;
                Point P(Vec3 v) => new Point(r.X + (Mirror ? 1 - v.X : v.X) * r.Width, r.Y + v.Y * r.Height);
                var bone = new SolidColorBrush(Color.FromArgb(170, 255, 196, 0));
                foreach (var (a, b) in Bones)
                {
                    var p1 = P(h[a]); var p2 = P(h[b]);
                    HandOverlay.Children.Add(new Line { X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y, Stroke = bone, StrokeThickness = 2.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                }
            }
        }
    }
}
