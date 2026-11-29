using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace OdySee.HubApp
{
    /// <summary>
    /// The tray icon's right-click menu, in the look of the in-game panel (Ctrl+Alt+O): a dark rounded card with the cyan
    /// accent, pill rows with icons. 3D on/off, 2D → 3D or SBS weaving for what is on the Odyssey right now, brightness, the Hub,
    /// quit. Opens at the mouse, closes when it loses the focus or an entry is picked.
    /// </summary>
    public sealed class TrayMenu : Window
    {
        public sealed class Actions
        {
            public Func<bool?> Is3D = () => null;                 // null: monitor not answering
            public Func<Task> Toggle3D = () => Task.CompletedTask;
            public Func<bool> ConversionRunning = () => false;
            public Action StartConversion = () => { }, StartSbs = () => { }, StopConversion = () => { };
            public Func<int?> Brightness = () => null; public Action<int> SetBrightness = _ => { };
            public Func<bool> PictureModes = () => false; public Func<byte?> PictureMode = () => null; public Action<byte> SetPictureMode = _ => { };
            public Action OpenHub = () => { }, OpenPanelHelp = () => { }, Quit = () => { };
            public string PanelHotkey = "";
        }

        private readonly Actions _a;
        private readonly StackPanel _rows = new();

        public TrayMenu(Actions a)
        {
            _a = a;
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true;
            ShowInTaskbar = false; ResizeMode = ResizeMode.NoResize; Width = 340; SizeToContent = SizeToContent.Height;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"); FontSize = 14; Foreground = Res("Text") as Brush ?? Brushes.White;
            Content = new Border
            {
                CornerRadius = new CornerRadius(22), Padding = new Thickness(14, 14, 14, 12), Margin = new Thickness(12),
                Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x13, 0x16, 0x1D)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0x00, 0xE5, 0xF0)), BorderThickness = new Thickness(1),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 0, Opacity = 0.55 },
                Child = _rows,
            };
            Deactivated += (_, _) => Close();
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
            Build();
            Lang.Apply(this);
        }

        private object Res(string k) => TryFindResource(k) ?? Application.Current?.TryFindResource(k);

        private void Build()
        {
            _rows.Children.Clear();
            bool? on = _a.Is3D();
            // header
            var head = new DockPanel { Margin = new Thickness(6, 0, 6, 10) };
            var dot = new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center, Fill = on == null ? (Res("Warn") as Brush ?? Brushes.Orange) : on == true ? (Res("Accent") as Brush ?? Brushes.Cyan) : (Res("Muted") as Brush ?? Brushes.Gray) };
            DockPanel.SetDock(dot, Dock.Right); head.Children.Add(dot);
            var status = new TextBlock { Text = Lang.T(on == null ? "no Odyssey 3D connected" : on == true ? "3D is on" : "connected · 2D"), Foreground = Res("Sub") as Brush, FontSize = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(status, Dock.Right); head.Children.Add(status);
            head.Children.Add(new TextBlock { Text = "OdySee", FontSize = 16, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") });
            _rows.Children.Add(head);

            // 3D switch as a wide pill
            var big = Row("", Lang.T(on == true ? "Switch to 2D" : "Switch to 3D"), Lang.T(on == true ? "The Odyssey leaves its 3D mode" : "The Odyssey switches its lens to 3D"), async () => { await _a.Toggle3D(); }, accent: on == true);
            big.IsEnabled = on != null;
            _rows.Children.Add(big);

            _rows.Children.Add(Overline("FOR THE ACTIVE WINDOW"));
            if (_a.ConversionRunning())
                _rows.Children.Add(Row("", Lang.T("Stop 3D for the window"), Lang.T("Back to the normal picture"), () => { _a.StopConversion(); return Task.CompletedTask; }));
            else
            {
                _rows.Children.Add(Row("", Lang.T("2D → 3D for the active window"), Lang.T("Depth by AI for whatever is on the Odyssey"), () => { _a.StartConversion(); return Task.CompletedTask; }));
                _rows.Children.Add(Row("", Lang.T("Enable SBS mode for the active window"), Lang.T("The window already shows side by side: woven for the lens"), () => { _a.StartSbs(); return Task.CompletedTask; }));
            }

            // brightness
            _rows.Children.Add(Overline("BRIGHTNESS"));
            int? b = _a.Brightness();
            var br = new DockPanel { Margin = new Thickness(6, 2, 6, 6) };
            var val = new TextBlock { Text = b.HasValue ? b + " %" : "n/a", Width = 48, TextAlignment = TextAlignment.Right, FontWeight = FontWeights.SemiBold, Foreground = Res("Accent") as Brush, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(val, Dock.Right); br.Children.Add(val);
            var sld = new Slider { Minimum = 0, Maximum = 100, Value = b ?? 50, IsEnabled = b.HasValue, VerticalAlignment = VerticalAlignment.Center, SmallChange = 5, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 5 };
            sld.ValueChanged += (_, e) => val.Text = (int)e.NewValue + " %";
            sld.PreviewMouseUp += (_, _) => _a.SetBrightness((int)sld.Value);
            sld.PreviewKeyUp += (_, _) => _a.SetBrightness((int)sld.Value);
            br.Children.Add(sld);
            _rows.Children.Add(br);

            // picture mode (the tray panel's tiles), only when the monitor takes it over DDC/CI
            if (_a.PictureModes())
            {
                _rows.Children.Add(Overline("PICTURE MODE"));
                byte? pm = _a.PictureMode();
                var grid = new UniformGrid { Columns = 4, Margin = new Thickness(2, 2, 2, 4) };
                foreach (var (code, label) in new (byte, string)[] { (0x00, "Standard"), (0x02, "Mixed"), (0x03, "Movie"), (0x05, "Games") })
                {
                    bool sel = pm == code; var accentB = Res("Accent") as Brush ?? Brushes.Cyan;
                    var tile = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(4, 8, 4, 8), Margin = new Thickness(2), BorderThickness = new Thickness(1),
                        Background = sel ? new SolidColorBrush(Color.FromArgb(0x26, 0x00, 0xE5, 0xF0)) : (Res("Field") as Brush ?? Brushes.Black), BorderBrush = sel ? accentB : Res("CardBorder") as Brush,
                        Child = new TextBlock { Text = Lang.T(label), FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Foreground = sel ? accentB : Res("Text") as Brush } };
                    var btn = new Button { Content = tile, Cursor = Cursors.Hand, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
                    btn.Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
                    byte c = code; btn.Click += (_, _) => { _a.SetPictureMode(c); Build(); };
                    grid.Children.Add(btn);
                }
                _rows.Children.Add(grid);
            }

            _rows.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)), Margin = new Thickness(6, 6, 6, 6) });
            _rows.Children.Add(Row("", Lang.T("Open OdySee Hub"), null, () => { _a.OpenHub(); return Task.CompletedTask; }, compact: true));
            if (!string.IsNullOrWhiteSpace(_a.PanelHotkey))
                _rows.Children.Add(Row("", Lang.T("In-game 3D settings"), _a.PanelHotkey.Replace("+", " + ") + " " + Lang.T("in the game"), () => { _a.OpenPanelHelp(); return Task.CompletedTask; }, compact: true));
            _rows.Children.Add(Row("", Lang.T("Quit"), null, () => { _a.Quit(); return Task.CompletedTask; }, compact: true));
        }

        private TextBlock Overline(string text) => new TextBlock
        {
            Text = Lang.T(text), Style = Res("Overline") as Style, Margin = new Thickness(8, 12, 6, 4), FontSize = 11,
            Foreground = Res("Muted") as Brush ?? Brushes.Gray,
        };

        /// <summary>A pill row: icon, title, optional subtitle; hover outline in the accent like the panel's pills.</summary>
        private Button Row(string glyph, string title, string sub, Func<Task> click, bool accent = false, bool compact = false)
        {
            var accentBrush = Res("Accent") as Brush ?? Brushes.Cyan;
            var icon = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = compact ? 15 : 18, Width = 26, VerticalAlignment = VerticalAlignment.Center, Foreground = accent ? accentBrush : Res("Sub") as Brush, Margin = new Thickness(0, 0, 12, 0) };
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = compact ? 13.5 : 14.5, TextTrimming = TextTrimming.CharacterEllipsis });
            if (!string.IsNullOrEmpty(sub)) texts.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = Res("Sub") as Brush, TextTrimming = TextTrimming.CharacterEllipsis });
            var dock = new DockPanel(); dock.Children.Add(icon); dock.Children.Add(texts);
            var border = new Border
            {
                CornerRadius = new CornerRadius(14), Padding = new Thickness(12, compact ? 7 : 10, 12, compact ? 7 : 10), Child = dock,
                Background = accent ? new SolidColorBrush(Color.FromArgb(0x26, 0x00, 0xE5, 0xF0)) : compact ? Brushes.Transparent : (Res("Field") as Brush ?? new SolidColorBrush(Color.FromRgb(0x1A, 0x1F, 0x29))),
                BorderBrush = accent ? accentBrush : (compact ? Brushes.Transparent : Res("CardBorder") as Brush), BorderThickness = new Thickness(1),
            };
            var btn = new Button { Content = border, Margin = new Thickness(0, 0, 0, compact ? 2 : 6), Cursor = Cursors.Hand, Focusable = true, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0) };
            btn.Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
            btn.MouseEnter += (_, _) => { if (btn.IsEnabled) { border.BorderBrush = accentBrush; if (compact) border.Background = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)); } };
            btn.MouseLeave += (_, _) => { border.BorderBrush = accent ? accentBrush : (compact ? Brushes.Transparent : Res("CardBorder") as Brush); if (compact) border.Background = Brushes.Transparent; };
            btn.IsEnabledChanged += (_, _) => btn.Opacity = btn.IsEnabled ? 1 : 0.45;
            btn.Click += async (_, _) => { Close(); try { await click(); } catch { } };
            return btn;
        }

        /// <summary>Opens at the mouse position (above it near the taskbar), inside the work area.</summary>
        public void ShowAtCursor()
        {
            Opacity = 0; Show(); UpdateLayout();
            var p = System.Windows.Forms.Control.MousePosition;
            var src = PresentationSource.FromVisual(this);
            double sx = src?.CompositionTarget?.TransformFromDevice.M11 ?? 1, sy = src?.CompositionTarget?.TransformFromDevice.M22 ?? 1;
            double mx = p.X * sx, my = p.Y * sy;
            var wa = SystemParameters.WorkArea;
            Left = Math.Clamp(mx - ActualWidth + 24, wa.Left, wa.Right - ActualWidth);
            Top = Math.Clamp(my - ActualHeight + 12, wa.Top, wa.Bottom - ActualHeight);
            Opacity = 1;
            Activate();
        }
    }
}
