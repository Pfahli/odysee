using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace OdySee.HubApp
{
    /// <summary>Small brightness indicator shown above the taskbar, like the Windows volume/brightness flyout.</summary>
    public partial class BrightnessOsd : Window
    {
        private readonly DispatcherTimer _hide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };

        public BrightnessOsd()
        {
            InitializeComponent();
            Lang.Apply(this);
            _hide.Tick += (_, __) =>
            {
                _hide.Stop();
                var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(250));
                fade.Completed += (s, e) => Hide();
                BeginAnimation(OpacityProperty, fade);
            };
        }

        public void ShowValue(int percent)
        {
            percent = Math.Max(0, Math.Min(100, percent));
            Bar.Width = 220 * percent / 100.0;
            TxtValue.Text = percent + " %";
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
            if (!IsVisible) Show();
            UpdateLayout();
            var wa = SystemParameters.WorkArea;
            Left = wa.Left + (wa.Width - ActualWidth) / 2;
            Top = wa.Bottom - ActualHeight - 24;
            _hide.Stop(); _hide.Start();
        }
    }
}
