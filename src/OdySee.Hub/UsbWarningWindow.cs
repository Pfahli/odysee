using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace OdySee.HubApp
{
    /// <summary>
    /// The warning when 3D is switched on while the Odyssey 3D's USB upstream cable is missing (no eye tracking, the lens stays
    /// 2D). It keeps checking while it is open and goes on by itself once the cable is plugged in. Shown only then: no banner
    /// and no tray message otherwise (the cable also drops while the monitor is in standby).
    /// </summary>
    public sealed class UsbWarningWindow : Window
    {
        public enum Answer { Connected, Anyway, Cancel }
        public Answer Result { get; private set; } = Answer.Cancel;

        private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly TextBlock _state = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) };

        public UsbWarningWindow(string what)
        {
            Title = "OdySee";
            Width = 560; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen; Topmost = true;
            Background = Res("Bg") as Brush ?? Brushes.Black; Foreground = Res("Text") as Brush ?? Brushes.White;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"); FontSize = 14;
            try { Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/odysee.ico")); } catch { }

            var warn = Res("Warn") as Brush ?? Brushes.Orange;
            var root = new StackPanel { Margin = new Thickness(28, 24, 28, 22) };
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var icon = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 34, Foreground = warn, Margin = new Thickness(0, 2, 16, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(icon, Dock.Left); head.Children.Add(icon);
            var titles = new StackPanel();
            titles.Children.Add(new TextBlock { Text = (Lang.T(what) ?? "3D").ToUpperInvariant(), Style = Res("Overline") as Style });
            titles.Children.Add(new TextBlock { Text = Lang.T("The Odyssey 3D's USB cable is not connected"), FontSize = 22, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), Margin = new Thickness(0, 2, 0, 0) });
            head.Children.Add(titles);
            root.Children.Add(head);
            root.Children.Add(new TextBlock
            {
                Text = Lang.T("Without the monitor's USB upstream cable there is no eye tracking: the picture is not woven and the screen does not switch to 3D (you would only see two pictures side by side)."),
                Style = Res("Hint") as Style, TextWrapping = TextWrapping.Wrap,
            });
            root.Children.Add(new TextBlock
            {
                Text = Lang.T("Connect the cable from the monitor's USB-B port (upstream) to the PC. If the monitor was in standby, wake it up first."),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
            });
            _state.Text = Lang.T("Waiting for the cable … OdySee goes on by itself once it is connected.");
            _state.Foreground = Res("Muted") as Brush ?? Brushes.Gray;
            root.Children.Add(_state);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            var cancel = new Button { Content = Lang.T("Cancel"), Style = Res("GhostButton") as Style, MinWidth = 110, Margin = new Thickness(0, 0, 10, 0) };
            cancel.Click += (_, _) => Finish(Answer.Cancel);
            var anyway = new Button { Content = Lang.T("Continue anyway"), Style = Res("GhostButton") as Style, MinWidth = 150, Margin = new Thickness(0, 0, 10, 0) };
            anyway.Click += (_, _) => Finish(Answer.Anyway);
            var again = new Button { Content = Lang.T("Check again"), Style = Res("AccentButton") as Style, MinWidth = 140 };
            again.Click += (_, _) => Check(true);
            buttons.Children.Add(cancel); buttons.Children.Add(anyway); buttons.Children.Add(again);
            root.Children.Add(buttons);
            Content = root;
            Lang.Apply(this);

            _poll.Tick += (_, _) => Check(false);
            Loaded += (_, _) => _poll.Start();
            Closed += (_, _) => _poll.Stop();
        }

        private bool _checking;
        private async void Check(bool byHand)
        {
            if (_checking) return;
            _checking = true;
            try
            {
                bool? ok = Environment.GetEnvironmentVariable("ODYSEE_USB_FAKE_MISSING") == "1" ? false : await Task.Run(OdySee.Displays.OdysseyUsb.Connected);   // test: pretend the cable is missing
                if (ok != false) { Finish(Answer.Connected); return; }
                if (byHand) _state.Text = Lang.T("Still not connected. Check the cable at the monitor's USB-B port and at the PC.");
            }
            finally { _checking = false; }
        }

        private void Finish(Answer a) { Result = a; _poll.Stop(); if (IsLoaded) Close(); }

        private object Res(string key) => TryFindResource(key) ?? Application.Current?.TryFindResource(key);
    }
}
