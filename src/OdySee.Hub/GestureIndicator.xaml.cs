using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace OdySee.HubApp
{
    /// <summary>
    /// Lower-right gesture indicator: the gesture's hand illustration inside a ring that fills while the pose is held,
    /// then a check mark with the action once it fires. Click-through, never takes focus, fades out by itself.
    /// </summary>
    public partial class GestureIndicator : Window
    {
        private readonly DispatcherTimer _hide = new DispatcherTimer();
        private bool _showingFired;
        private string _key;

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);

        public GestureIndicator()
        {
            InitializeComponent();
            Lang.Apply(this);
            _hide.Tick += (_, __) => { _hide.Stop(); FadeOut(); };
            SourceInitialized += (_, __) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                // WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE: clicks go to the app below
                SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x20 | 0x80000 | 0x80 | 0x08000000);
            };
        }

        /// <summary>A hold in progress (0…1). <paramref name="tile"/> is created only when the gesture changes.</summary>
        public void ShowProgress(string key, Func<FrameworkElement> tile, string gesture, string action, float progress, double holdSeconds)
        {
            if (_showingFired && key == _key) return;  // keep the ✓ until it fades
            _showingFired = false;
            SetContent(key, tile, gesture, action);
            Check.Visibility = Visibility.Collapsed;
            TxtHint.Text = $"hold {holdSeconds:0.0} s";
            SetArc(progress);
            Appear();
            _hide.Stop(); _hide.Interval = TimeSpan.FromMilliseconds(350); _hide.Start(); // disappears if updates stop (pose released)
        }

        /// <summary>The gesture fired: full ring + ✓, then fade.</summary>
        public void ShowFired(string key, Func<FrameworkElement> tile, string gesture, string action)
        {
            SetContent(key, tile, gesture, action);
            _showingFired = true;
            SetArc(1);
            Check.Visibility = Visibility.Visible;
            TxtHint.Text = Lang.T("detected");
            Appear();
            _hide.Stop(); _hide.Interval = TimeSpan.FromMilliseconds(1300); _hide.Start();
        }

        private void SetContent(string key, Func<FrameworkElement> tile, string gesture, string action)
        {
            if (key != _key) { _key = key; TileHost.Content = tile(); }
            TxtGesture.Text = gesture;
            TxtAction.Text = action;
        }

        private void SetArc(float p)
        {
            p = Math.Max(0, Math.Min(1, p));
            FullRing.Visibility = p >= 0.999f ? Visibility.Visible : Visibility.Collapsed;
            if (p >= 0.999f || p <= 0.001f) { Arc.Data = null; return; }
            double r = 43, cx = 46, cy = 46, a = p * 2 * Math.PI;
            var start = new Point(cx, cy - r);
            var end = new Point(cx + r * Math.Sin(a), cy - r * Math.Cos(a));
            var fig = new PathFigure { StartPoint = start, IsClosed = false };
            fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, p > 0.5f, SweepDirection.Clockwise, true));
            Arc.Data = new PathGeometry(new[] { fig });
        }

        private void Appear()
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
            if (!IsVisible) Show();
            UpdateLayout();
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - ActualWidth - 16;
            Top = wa.Bottom - ActualHeight - 16;
        }

        private void FadeOut()
        {
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(250));
            fade.Completed += (s, e) => { if (Opacity < 0.05) { Hide(); _showingFired = false; _key = null; } };
            BeginAnimation(OpacityProperty, fade);
        }
    }
}
