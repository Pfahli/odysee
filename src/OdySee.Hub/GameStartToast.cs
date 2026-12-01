using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace OdySee.HubApp
{
    /// <summary>
    /// "Starting …" at the bottom right while a game starts: its cover and title, what happens now (3D layer, monitor, the
    /// launcher, the game), the time so far and a moving bar. Some games take a while (GTA V: about 20 s until the Rockstar
    /// launcher shows), so the click visibly did something. Never takes the focus; closes once the game's process runs,
    /// shows an error when it does not start.
    /// </summary>
    public sealed class GameStartToast : Window
    {
        private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(0, 3, 0, 0) };
        private readonly TextBlock _time = new() { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        private readonly ProgressBar _bar = new() { IsIndeterminate = true, Height = 3, Margin = new Thickness(0, 10, 0, 0), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)) };
        private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(500) };
        private readonly DateTime _start = DateTime.Now;
        private readonly string _exeName;
        private readonly bool _viaLauncher;
        private bool _done;

        public GameStartToast(string title, ImageSource cover, string gameExe, bool viaLauncher, string launcherName, string note = null)
        {
            _exeName = gameExe != null ? Path.GetFileNameWithoutExtension(gameExe) : null;
            _viaLauncher = viaLauncher;
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; ShowActivated = false; Focusable = false;
            Width = 440; SizeToContent = SizeToContent.Height;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            Foreground = Res("Text") as Brush ?? Brushes.White;
            _bar.Foreground = Res("Accent") as Brush ?? Brushes.Cyan;
            _status.Foreground = Res("Sub") as Brush ?? Brushes.LightGray;
            _time.Foreground = Res("Muted") as Brush ?? Brushes.Gray;

            var row = new DockPanel();
            var art = _art = new Border { Width = 60, Height = 80, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 14, 0), Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x1F, 0x29)) };
            if (cover != null) art.Background = new ImageBrush(cover) { Stretch = Stretch.UniformToFill };
            DockPanel.SetDock(art, Dock.Left); row.Children.Add(art);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var head = new DockPanel();
            DockPanel.SetDock(_time, Dock.Right); head.Children.Add(_time);
            head.Children.Add(new TextBlock { Text = Lang.T("STARTING"), Style = Res("Overline") as Style, Foreground = Res("Accent") as Brush });
            text.Children.Add(head);
            text.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") });
            if (note != null) text.Children.Add(new TextBlock { Text = note, FontSize = 12, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), Foreground = Res("Warn") as Brush ?? Brushes.Orange });
            text.Children.Add(_status);
            text.Children.Add(_bar);
            row.Children.Add(text);
            Content = new Border
            {
                Child = row, Padding = new Thickness(14), CornerRadius = new CornerRadius(16),
                Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x10, 0x13, 0x1A)), BorderBrush = Res("CardBorder") as Brush, BorderThickness = new Thickness(1),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.5 },
            };
            _launcher = launcherName;
            Status(Lang.T("Preparing 3D …"));

            Loaded += (_, _) =>
            {
                var wa = SystemParameters.WorkArea;
                Left = wa.Right - ActualWidth - 24; Top = wa.Bottom - ActualHeight - 24;
                _tick.Start();
            };
            _tick.Tick += (_, _) => Tick();
            Closed += (_, _) => _tick.Stop();
        }

        private readonly string _launcher;
        private readonly Border _art;

        /// <summary>The cover once it is there (not loaded yet when the game was started right away): from the art cache or Steam.</summary>
        public async void LoadCover(string artKey, string title = null)
        {
            if (artKey == null || _art.Background is ImageBrush) return;
            try
            {
                string file = await SteamInfo.CoverAsync(artKey, title);
                if (file == null || !IsLoaded && _done) return;
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit(); bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bmp.DecodePixelWidth = 180; bmp.UriSource = new Uri(file); bmp.EndInit(); bmp.Freeze();
                _art.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
            }
            catch { }
        }

        private void Status(string s) => _status.Text = string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s.Substring(1);   // "der Rockstar …" at the start

        private void Tick()
        {
            var t = DateTime.Now - _start;
            _time.Text = $"{(int)t.TotalMinutes}:{t.Seconds:00}";
            if (_done || _exeName == null) return;
            // the game's process is there: it runs (its window follows by itself)
            bool running = false;
            try { running = Process.GetProcessesByName(_exeName).Length > 0; } catch { }
            if (running) Finish(Lang.T("The game is running"), ok: true);
            else if (_viaLauncher && t.TotalSeconds > 45) Status(string.Format(Lang.T("Waiting for {0} … sign in or confirm there if it asks"), _launcher));
        }

        /// <summary>A line of the session's log: turned into what the player should know.</summary>
        public void OnLog(string line)
        {
            if (_done || line == null) return;
            if (line.Contains("installed into") || line.Contains("layer placed")) Status(Lang.T("3D layer ready"));
            else if (line.StartsWith("display 3D")) Status(Lang.T("Switching the monitor to 3D …"));
            else if (line.StartsWith("starting ")) Status(_viaLauncher ? string.Format(Lang.T("Opening {0} …"), _launcher) : Lang.T("Starting the game …"));
            else if (line.Contains("game process not seen")) Finish(Lang.T("The game did not start"), ok: false);
        }

        /// <summary>The session ended or failed before the game was seen.</summary>
        public void Failed(string message) => Finish(message ?? Lang.T("The game did not start"), ok: false);

        private async void Finish(string text, bool ok)
        {
            if (_done) return;
            _done = true;
            _bar.IsIndeterminate = false; _bar.Value = 1; _bar.Maximum = 1;
            if (!ok) _bar.Foreground = Res("Warn") as Brush ?? Brushes.Orange;
            Status(text);
            await System.Threading.Tasks.Task.Delay(ok ? 2500 : 7000);
            try { Close(); } catch { }
        }

        public void CloseNow() { if (!_done) { _done = true; try { Close(); } catch { } } }

        private object Res(string key) => TryFindResource(key) ?? Application.Current?.TryFindResource(key);
    }
}
