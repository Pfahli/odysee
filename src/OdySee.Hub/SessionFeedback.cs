using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace OdySee.HubApp
{
    /// <summary>What happened in one 3D game session (filled by the Games page, read by the feedback window).</summary>
    public sealed class GameSessionResult
    {
        public string Title, Key, StoreId, Exe, Layer, Mode;
        public DateTime Start, End;
        public int? ExitCode;
        /// <summary>The session did not start (the message), or the game process was never seen.</summary>
        public string StartError;
        public bool ProcessSeen = true;
        public List<string> Log = new();
        public TimeSpan Played => End - Start;
    }

    /// <summary>A crash found for a session: from Windows Error Reporting (faulting module, exception code) or the exit code.</summary>
    public sealed class CrashInfo
    {
        public string Summary, Module, Code, Source;
    }

    /// <summary>
    /// After a 3D game session: crash detection, the report for GitHub (prefilled issue in the browser: the user checks it and
    /// sends it with their own account; no token in the app) and the local ratings (%LOCALAPPDATA%\OdySee\games\ratings.json).
    /// </summary>
    public static class SessionFeedback
    {
        public const string NewIssueUrl = "https://github.com/" + Updater.Repo + "/issues/new";

        // ---------------------------------------------------------------- crash detection
        /// <summary>
        /// A crash: Windows Error Reporting logged one for the game exe during the session (Application Error 1000 / hang 1002),
        /// or the exit code is a Windows error status (0xC0000005 …), or the session did not start. Null: it ended normally.
        /// </summary>
        public static CrashInfo Detect(GameSessionResult r)
        {
            if (r.StartError != null) return new CrashInfo { Summary = r.StartError, Source = "start" };
            var wer = FromEventLog(r);
            if (wer != null) return wer;
            if (r.ExitCode is int code && (uint)code >= 0xC0000000 && (uint)code <= 0xCFFFFFFF && (uint)code != 0xC000013A)   // NTSTATUS errors; -1 and Ctrl+C are normal exits
                return new CrashInfo { Summary = $"exit code 0x{(uint)code:X8} ({Status((uint)code)})", Code = $"0x{(uint)code:X8}", Source = "exit code" };
            if (!r.ProcessSeen) return new CrashInfo { Summary = "the game did not start (its process was never seen)", Source = "start" };
            return null;
        }

        private static string Status(uint c) => c switch
        {
            0xC0000005 => "access violation", 0xC0000409 => "stack buffer overrun", 0xC00000FD => "stack overflow",
            0xC0000374 => "heap corruption", 0xC0000135 => "a DLL was not found", 0xC0000142 => "a DLL failed to initialise",
            0xC000041D => "unhandled exception in a callback", 0xC0000417 => "invalid parameter", _ => "Windows error status",
        };

        private static CrashInfo FromEventLog(GameSessionResult r)
        {
            if (string.IsNullOrEmpty(r.Exe)) return null;
            try
            {
                string exe = Path.GetFileName(r.Exe), since = r.Start.AddSeconds(-5).ToUniversalTime().ToString("o");
                var q = new EventLogQuery("Application", PathType.LogName,
                    $"*[System[(Provider[@Name='Application Error'] or Provider[@Name='Application Hang']) and (EventID=1000 or EventID=1002) and TimeCreated[@SystemTime>='{since}']]]");
                using var reader = new EventLogReader(q);
                for (EventRecord e = reader.ReadEvent(); e != null; e = reader.ReadEvent())
                    using (e)
                    {
                        var p = e.Properties.Select(x => x.Value?.ToString() ?? "").ToList();
                        if (p.Count == 0 || !string.Equals(p[0], exe, StringComparison.OrdinalIgnoreCase)) continue;
                        if (e.TimeCreated > r.End.AddSeconds(60)) continue;
                        if (e.Id == 1002) return new CrashInfo { Summary = exe + " stopped responding (Windows closed it)", Source = "Windows Error Reporting" };
                        string module = p.Count > 3 ? p[3] : null, code = p.Count > 6 ? p[6] : null;
                        if (code != null && !code.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) code = "0x" + code;
                        string status = uint.TryParse(code?[2..], System.Globalization.NumberStyles.HexNumber, null, out var c) ? Status(c) : "crash";
                        return new CrashInfo { Summary = $"{exe} crashed in {module} ({status}, {code})", Module = module, Code = code, Source = "Windows Error Reporting" };
                    }
            }
            catch { }   // no access to the event log: the exit code decides
            return null;
        }

        // ---------------------------------------------------------------- the report
        /// <summary>The report as Markdown for a GitHub issue; personal paths and the user name are taken out.</summary>
        public static string Report(GameSessionResult r, CrashInfo crash, int stars, IEnumerable<string> tags, string text)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(text)) sb.AppendLine(text.Trim()).AppendLine();
            sb.AppendLine("| | |").AppendLine("|---|---|");
            sb.AppendLine($"| Game | {r.Title} ({(r.StoreId != null ? r.Key : "added by hand")}) |");
            sb.AppendLine($"| Exe | {(r.Exe != null ? Path.GetFileName(r.Exe) : "not found")} |");
            sb.AppendLine($"| 3D layer | {r.Layer} ({r.Mode}) |");
            sb.AppendLine($"| Played | {(int)r.Played.TotalMinutes} min {r.Played.Seconds} s |");
            if (stars > 0) sb.AppendLine($"| Rating | {new string('★', stars)}{new string('☆', 5 - stars)} |");
            var t = tags?.ToList();
            if (t?.Count > 0) sb.AppendLine($"| Noticed | {string.Join(", ", t)} |");
            if (crash != null) sb.AppendLine($"| Crash | {crash.Summary} (found by: {crash.Source}) |");
            if (r.ExitCode != null) sb.AppendLine($"| Exit code | {r.ExitCode} |");
            sb.AppendLine($"| OdySee | {Updater.Current.ToString()} |");
            sb.AppendLine($"| Windows | {Environment.OSVersion.Version} |");
            sb.AppendLine($"| GPU | {Gpu()} |");
            var log = r.Log.TakeLast(40).ToList();
            if (log.Count > 0) sb.AppendLine().AppendLine("<details><summary>Session log</summary>").AppendLine().AppendLine("```").AppendLine(string.Join("\n", log)).AppendLine("```").AppendLine("</details>");
            return Clean(sb.ToString());
        }

        /// <summary>Takes personal details out: the profile folder and the user name.</summary>
        public static string Clean(string s)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), user = Environment.UserName;
            if (!string.IsNullOrEmpty(home)) s = s.Replace(home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            if (user.Length >= 3) s = System.Text.RegularExpressions.Regex.Replace(s, System.Text.RegularExpressions.Regex.Escape(user), "<user>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return s;
        }

        private static string _gpu;
        private static string Gpu()
        {
            if (_gpu != null) return _gpu;
            try
            {
                using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000");
                _gpu = (k?.GetValue("DriverDesc") as string ?? "unknown") + (k?.GetValue("DriverVersion") is string v ? " (driver " + v + ")" : "");
            }
            catch { _gpu = "unknown"; }
            return _gpu;
        }

        /// <summary>Opens a new GitHub issue in the browser with title, labels and the report filled in (the URL stays below GitHub's limit).</summary>
        public static void OpenIssue(string title, string body, string label)
        {
            string Url(string b) => $"{NewIssueUrl}?labels={Uri.EscapeDataString(label)}&title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(b)}";
            string url = Url(body);
            if (url.Length > 7500)                                              // too long: drop the oldest log lines
            {
                var lines = body.Split('\n').ToList();
                int start = lines.FindIndex(l => l.StartsWith("```"));
                while (url.Length > 7500 && start >= 0 && lines.Count > start + 3) { lines.RemoveAt(start + 1); url = Url(string.Join("\n", lines)); }
                if (url.Length > 7500) url = Url(body[..Math.Min(body.Length, 2500)] + "\n…");
            }
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        // ---------------------------------------------------------------- local ratings
        public sealed class Rating
        {
            public string Key { get; set; }
            public string Title { get; set; }
            public string Layer { get; set; }
            public int Stars { get; set; }
            public List<string> Tags { get; set; } = new();
            public string Comment { get; set; }
            public bool Crashed { get; set; }
            public DateTime Date { get; set; }
            public string Version { get; set; }
        }

        private static string RatingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "games", "ratings.json");

        public static List<Rating> Ratings()
        {
            try { return File.Exists(RatingsFile) ? JsonSerializer.Deserialize<List<Rating>>(File.ReadAllText(RatingsFile)) ?? new() : new(); }
            catch { return new(); }
        }

        public static void Save(Rating r)
        {
            if (Demo.On) return;
            var all = Ratings(); all.Add(r);
            try { Directory.CreateDirectory(Path.GetDirectoryName(RatingsFile)); File.WriteAllText(RatingsFile, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true })); } catch { }
        }

        /// <summary>The latest rating of a game (null: never rated).</summary>
        public static Rating Latest(string key) => Ratings().Where(x => x.Key == key && x.Stars > 0).OrderByDescending(x => x.Date).FirstOrDefault();
    }

    /// <summary>
    /// The window after a 3D game session. Normal end: "How was … in 3D?" with stars, quick tags and a comment, optionally shared
    /// on GitHub. Crash: what happened, the automatic report (shown before anything is sent) and "Report on GitHub".
    /// </summary>
    public sealed class FeedbackWindow : Window
    {
        private static readonly string[] TagNames = { "Great depth", "Looked flat", "Double picture / eyes swapped", "Flicker", "Slow", "HUD or menus wrong" };
        private readonly GameSessionResult _r;
        private readonly CrashInfo _crash;
        private int _stars;
        private readonly List<ToggleButton> _starButtons = new(), _tags = new();
        private readonly TextBox _text = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, MaxHeight = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly CheckBox _share = new(), _dontAsk = new();
        private readonly TextBlock _fiveNote = new() { TextWrapping = TextWrapping.Wrap };
        private readonly TextBox _preview = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        /// <summary>The user ticked "Don't ask after games".</summary>
        public bool StopAsking => _dontAsk.IsChecked == true;

        public FeedbackWindow(GameSessionResult r, CrashInfo crash)
        {
            _r = r; _crash = crash;
            Title = "OdySee";
            Width = 560; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen; Topmost = true; ShowInTaskbar = true;
            Background = Res("Bg") as Brush ?? Brushes.Black; Foreground = Res("Text") as Brush ?? Brushes.White;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"); FontSize = 14;
            try { Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/odysee.ico")); } catch { }

            var root = new StackPanel { Margin = new Thickness(28, 24, 28, 22) };
            root.Children.Add(new TextBlock { Text = (crash == null ? "ODYSEE 3D · " : "ODYSEE 3D · ") + r.Layer?.ToUpperInvariant(), Style = Res("Overline") as Style });
            root.Children.Add(new TextBlock
            {
                Text = crash == null ? string.Format(Lang.T("How was {0} in 3D?"), r.Title) : string.Format(Lang.T("{0} closed unexpectedly"), r.Title),
                FontSize = 24, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6),
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            });
            root.Children.Add(new TextBlock
            {
                Text = crash == null ? string.Format(Lang.T("Played {0} min. Your rating helps others with this game."), (int)Math.Max(1, r.Played.TotalMinutes))
                                     : Lang.T("OdySee noticed a crash: ") + crash.Summary,
                Style = Res("Hint") as Style, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16),
            });

            if (crash == null)
            {
                var stars = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
                for (int i = 1; i <= 5; i++)
                {
                    int n = i;
                    var b = new ToggleButton { Content = "★", FontSize = 30, Width = 50, Height = 50, Margin = new Thickness(0, 0, 4, 0), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = n + " / 5", Template = StarTemplate() };
                    b.Click += (_, _) => SetStars(n);
                    _starButtons.Add(b); stars.Children.Add(b);
                }
                root.Children.Add(stars);
                _fiveNote.Text = Lang.T("5 stars: OdySee will not ask about this game again."); _fiveNote.Style = Res("Hint") as Style; _fiveNote.Visibility = Visibility.Collapsed; _fiveNote.Margin = new Thickness(0, -6, 0, 12);
                root.Children.Add(_fiveNote);
                var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
                foreach (var t in TagNames)
                {
                    var tb = new ToggleButton { Content = Lang.T(t), Tag = t, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(12, 5, 12, 5), Cursor = System.Windows.Input.Cursors.Hand, Template = ChipTemplate() };
                    _tags.Add(tb); wrap.Children.Add(tb);
                }
                root.Children.Add(wrap);
                root.Children.Add(new TextBlock { Text = Lang.T("Anything to add? (optional)"), Style = Res("Hint") as Style, Margin = new Thickness(0, 0, 0, 6) });
                root.Children.Add(Field(_text));
                _share.Content = Lang.T("Report to developers");
                _share.ToolTip = Lang.T("Opens the report on GitHub in your browser; you check it and send it there");
                _share.Margin = new Thickness(0, 12, 0, 0);
                root.Children.Add(_share);
            }
            else
            {
                root.Children.Add(new TextBlock { Text = Lang.T("What happened? (e.g. it crashed while loading a save, the picture froze)"), Style = Res("Hint") as Style, Margin = new Thickness(0, 0, 0, 6) });
                root.Children.Add(Field(_text));
                var exp = new Expander { Header = Lang.T("The automatic report"), Margin = new Thickness(0, 12, 0, 0), Foreground = Foreground };
                exp.Content = Field(_preview);
                exp.Expanded += (_, _) => _preview.Text = BuildReport();
                root.Children.Add(exp);
                root.Children.Add(new TextBlock { Text = Lang.T(ReportRelay.Available ? "The report becomes a public issue on GitHub (no account needed). It contains no user names or personal folders." : "Nothing is sent by itself: GitHub opens in your browser with the report filled in, and you send it there (a free GitHub account is needed)."), Style = Res("Hint") as Style, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });
            }

            _dontAsk.Content = Lang.T("Don't ask after games"); _dontAsk.Margin = new Thickness(0, 10, 0, 0);
            _dontAsk.Foreground = Res("Muted") as Brush ?? Brushes.Gray;
            root.Children.Add(_dontAsk);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var skip = new Button { Content = Lang.T(crash == null ? "Skip" : "Close"), Style = Res("GhostButton") as Style, MinWidth = 110, Margin = new Thickness(0, 0, 10, 0) };
            skip.Click += (_, _) => { if (crash != null) Keep(); Close(); };
            buttons.Children.Add(skip);
            if (crash != null)
            {
                var copy = new Button { Content = Lang.T("Copy report"), Style = Res("GhostButton") as Style, MinWidth = 120, Margin = new Thickness(0, 0, 10, 0) };
                copy.Click += (_, _) => { try { Clipboard.SetText(BuildReport()); } catch { } };
                buttons.Children.Add(copy);
            }
            var main = new Button { Content = Lang.T(crash == null ? "Save" : ReportRelay.Available ? "Send report" : "Report on GitHub"), Style = Res("AccentButton") as Style, MinWidth = 150 };
            _main = main; _others = buttons.Children.OfType<Button>().ToList();
            main.Click += (_, _) => Submit();
            buttons.Children.Add(main);
            root.Children.Add(buttons);
            Content = root;
            Lang.Apply(this);
        }

        private void SetStars(int n)
        {
            _stars = n;
            for (int i = 0; i < _starButtons.Count; i++) _starButtons[i].IsChecked = i < n;
            _fiveNote.Visibility = n == 5 ? Visibility.Visible : Visibility.Collapsed;
        }

        private List<string> Tags() => _tags.Where(t => t.IsChecked == true).Select(t => (string)t.Tag).ToList();

        private string BuildReport() => SessionFeedback.Report(_r, _crash, _stars, Tags(), _text.Text);

        private void Keep() => SessionFeedback.Save(new SessionFeedback.Rating
        {
            Key = _r.Key, Title = _r.Title, Layer = _r.Layer, Stars = _stars, Tags = Tags(), Comment = _text.Text?.Trim(),
            Crashed = _crash != null, Date = DateTime.Now, Version = Updater.Current.ToString(),
        });

        private Button _main; private List<Button> _others = new();

        private async void Submit()
        {
            Keep();
            string title = _crash != null ? $"Crash: {_r.Title} with {_r.Layer}" : $"{_r.Title} with {_r.Layer}: {_stars}/5";
            string kind = _crash != null ? "crash" : "rating", label = _crash != null ? "crash" : "compatibility";
            if (_crash == null && _share.IsChecked != true) { Close(); return; }
            string body = BuildReport();
            if (!ReportRelay.Available) { SessionFeedback.OpenIssue(title, body, label); Close(); return; }
            // straight to GitHub through the relay (no account); the browser stays the way out when it fails
            ReportRelay.Busy(_main, _others);
            try { string url = await ReportRelay.SendAsync(kind, title, body); ReportRelay.ShowResult(this, url, null, null); }
            catch (Exception ex) { ReportRelay.ShowResult(this, null, ex.Message, () => SessionFeedback.OpenIssue(title, body, label)); }
        }

        private Border Field(Control c)
        {
            c.Background = Brushes.Transparent; c.Foreground = Foreground; c.BorderThickness = new Thickness(0); c.Padding = new Thickness(10, 8, 10, 8);
            if (c is TextBox tb) tb.CaretBrush = Foreground;
            return new Border { Child = c, CornerRadius = new CornerRadius(10), Background = Res("Field") as Brush, BorderBrush = Res("CardBorder") as Brush, BorderThickness = new Thickness(1) };
        }

        // a star: grey, cyan when on or hovered
        private ControlTemplate StarTemplate()
        {
            var t = new ControlTemplate(typeof(ToggleButton));
            var text = new FrameworkElementFactory(typeof(TextBlock), "s");
            text.SetValue(TextBlock.TextProperty, "★"); text.SetValue(TextBlock.FontSizeProperty, 30.0);
            text.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(0x3A, 0x41, 0x4D)));
            text.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center); text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            var bg = new FrameworkElementFactory(typeof(Border)); bg.SetValue(Border.BackgroundProperty, Brushes.Transparent); bg.AppendChild(text);
            t.VisualTree = bg;
            var on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            on.Setters.Add(new Setter(TextBlock.ForegroundProperty, Res("Accent") as Brush ?? Brushes.Cyan, "s"));
            var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(TextBlock.ForegroundProperty, Res("AccentText") as Brush ?? Brushes.LightCyan, "s"));
            t.Triggers.Add(hover); t.Triggers.Add(on);
            return t;
        }

        // a tag: a pill, filled cyan-soft when on
        private ControlTemplate ChipTemplate()
        {
            var t = new ControlTemplate(typeof(ToggleButton));
            var b = new FrameworkElementFactory(typeof(Border), "b");
            b.SetValue(Border.CornerRadiusProperty, new CornerRadius(14)); b.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            b.SetValue(Border.BorderBrushProperty, Res("CardBorder") as Brush); b.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            b.SetValue(Border.PaddingProperty, new Thickness(12, 5, 12, 5));
            var c = new FrameworkElementFactory(typeof(ContentPresenter)); b.AppendChild(c);
            t.VisualTree = b;
            var on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            on.Setters.Add(new Setter(Border.BackgroundProperty, Res("AccentSoft") as Brush, "b"));
            on.Setters.Add(new Setter(Border.BorderBrushProperty, Res("Accent") as Brush, "b"));
            var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BorderBrushProperty, Res("Accent") as Brush, "b"));
            t.Triggers.Add(hover); t.Triggers.Add(on);
            return t;
        }

        private object Res(string key) => TryFindResource(key) ?? Application.Current?.TryFindResource(key);
    }
}
