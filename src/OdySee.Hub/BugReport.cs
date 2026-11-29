using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OdySee.HubApp
{
    /// <summary>
    /// "Report a bug" (the button beside the settings gear): common issues to tick, a description, a screenshot (the OdySee
    /// window as it was when the button was pressed, or a picture from disk) and the Hub's log, anonymised. GitHub cannot take
    /// files through a link, so "Report on GitHub" opens the issue with the text filled in, puts the screenshot on the clipboard
    /// (Ctrl+V in GitHub's text box) and opens a folder with the screenshot and the full log to drag into the report.
    /// </summary>
    public sealed class BugReportWindow : Window
    {
        private static readonly string[] Issues =
        {
            "No 3D / the picture stays flat", "3D looks wrong (double picture, eyes swapped)", "A game does not start",
            "Crash or freeze", "A video does not play", "The monitor does not switch to 3D", "Interface problem (layout, text, buttons)", "Other",
        };

        private readonly List<ToggleButton> _issues = new();
        private readonly TextBox _text = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100, MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly CheckBox _attachShot = new() { IsChecked = true }, _attachLog = new() { IsChecked = true };
        private readonly Image _thumb = new() { Height = 90, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBox _logView = new() { IsReadOnly = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11, Height = 180,
                                                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        private BitmapSource _shot;
        private string _log;

        public BugReportWindow(BitmapSource screenshot)
        {
            _shot = screenshot;
            Title = "OdySee";
            Width = 640; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen; Topmost = true;
            Background = Res("Bg") as Brush ?? Brushes.Black; Foreground = Res("Text") as Brush ?? Brushes.White;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"); FontSize = 14;
            try { Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/odysee.ico")); } catch { }

            var root = new StackPanel { Margin = new Thickness(28, 22, 28, 22) };
            root.Children.Add(new TextBlock { Text = "ODYSEE · " + Lang.T("REPORT A BUG"), Style = Res("Overline") as Style });
            root.Children.Add(new TextBlock { Text = Lang.T("What went wrong?"), FontSize = 24, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 4, 0, 12), FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") });

            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            foreach (var i in Issues)
            {
                var b = new ToggleButton { Content = Lang.T(i), Tag = i, Margin = new Thickness(0, 0, 8, 8), Cursor = System.Windows.Input.Cursors.Hand, Template = ChipTemplate() };
                _issues.Add(b); wrap.Children.Add(b);
            }
            root.Children.Add(wrap);
            root.Children.Add(new TextBlock { Text = Lang.T("Describe what happened and what you did before (the more detail, the easier to fix)"), Style = Res("Hint") as Style, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
            root.Children.Add(Field(_text));

            // screenshot
            var shotRow = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
            var pick = new Button { Content = Lang.T("Choose a picture…"), Style = Res("GhostButton") as Style, MinHeight = 34, VerticalAlignment = VerticalAlignment.Top };
            pick.Click += (_, _) => PickPicture();
            DockPanel.SetDock(pick, Dock.Right); shotRow.Children.Add(pick);
            var shotCol = new StackPanel();
            _attachShot.Content = Lang.T("Attach a screenshot");
            shotCol.Children.Add(_attachShot);
            shotCol.Children.Add(new Border { Child = _thumb, Margin = new Thickness(26, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(6), ClipToBounds = true });
            shotRow.Children.Add(shotCol);
            root.Children.Add(shotRow);
            ShowThumb();

            // log
            _log = BugReport.AnonymisedLog();
            _attachLog.Content = Lang.T("Attach the OdySee log (anonymised)"); _attachLog.Margin = new Thickness(0, 12, 0, 0);
            root.Children.Add(_attachLog);
            var exp = new Expander { Header = Lang.T("Show the log"), Margin = new Thickness(26, 4, 0, 0), Foreground = Foreground };
            exp.Expanded += (_, _) => _logView.Text = _log;
            exp.Content = Field(_logView);
            root.Children.Add(exp);
            root.Children.Add(new TextBlock
            {
                Text = Lang.T(ReportRelay.Available
                    ? "User names, personal folders, e-mail addresses, keys, links and video file names are taken out of the log. The report, the screenshot and the log become a public issue on GitHub (no account needed)."
                    : "User names, personal folders, e-mail addresses, keys, links and video file names are taken out of the log. Nothing is sent by itself: GitHub opens in your browser, the screenshot is on the clipboard (Ctrl+V in GitHub's text box), and a folder with the screenshot and the log opens to drag them in."),
                Style = Res("Hint") as Style, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0),
            });

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var cancel = new Button { Content = Lang.T("Cancel"), Style = Res("GhostButton") as Style, MinWidth = 110, Margin = new Thickness(0, 0, 10, 0) };
            cancel.Click += (_, _) => Close();
            var send = new Button { Content = Lang.T(ReportRelay.Available ? "Send report" : "Report on GitHub"), Style = Res("AccentButton") as Style, MinWidth = 160 };
            _send = send; _cancel = cancel;
            send.Click += (_, _) => Send();
            buttons.Children.Add(cancel); buttons.Children.Add(send);
            root.Children.Add(buttons);
            Content = root;
            Lang.Apply(this);
        }

        private void ShowThumb()
        {
            _thumb.Source = _shot;
            _attachShot.IsEnabled = _shot != null;
            if (_shot == null) _attachShot.IsChecked = false;
        }

        private void PickPicture()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Lang.T("Pictures") + "|*.png;*.jpg;*.jpeg;*.bmp" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                var bmp = new BitmapImage(); bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.UriSource = new Uri(dlg.FileName); bmp.EndInit(); bmp.Freeze();
                _shot = bmp; _attachShot.IsChecked = true; ShowThumb();
            }
            catch { }
        }

        private Button _send, _cancel;

        private async void Send()
        {
            var issues = _issues.Where(i => i.IsChecked == true).Select(i => (string)i.Tag).ToList();
            if (ReportRelay.Available)
            {
                // through the relay: the screenshot and the full log go along as files
                bool shot = _attachShot.IsChecked == true && _shot != null, log = _attachLog.IsChecked == true && !string.IsNullOrEmpty(_log);
                string t = "Bug: " + (issues.FirstOrDefault(i => i != "Other") ?? FirstLine(_text.Text) ?? "report");
                string body = BugReport.Body(issues, _text.Text, null, false) + (log ? "\n_The anonymised log is attached._" : "");
                var files = new List<ReportRelay.Attachment>();
                if (shot) files.Add(new ReportRelay.Attachment("screenshot.jpg", "image/jpeg", ReportRelay.Jpeg(_shot)));
                if (log) files.Add(new ReportRelay.Attachment("odysee-log.txt", "text/plain", Encoding.UTF8.GetBytes(_log)));
                ReportRelay.Busy(_send, new[] { _cancel });
                try { string url = await ReportRelay.SendAsync("bug", t, body, files); ReportRelay.ShowResult(this, url, null, null); }
                catch (Exception ex) { ReportRelay.ShowResult(this, null, ex.Message, () => SendInBrowser(issues)); }
                return;
            }
            SendInBrowser(issues);
            Close();
        }

        private void SendInBrowser(List<string> issues)
        {
            string folder = BugReport.SaveFolder(_attachShot.IsChecked == true ? _shot : null, _attachLog.IsChecked == true ? _log : null);
            string title = "Bug: " + (issues.FirstOrDefault(i => i != "Other") ?? FirstLine(_text.Text) ?? "report");
            BugReport.Open(title, BugReport.Body(issues, _text.Text, _attachLog.IsChecked == true ? _log : null, _attachShot.IsChecked == true && _shot != null));
            if (_attachShot.IsChecked == true && _shot != null) { try { Clipboard.SetImage(_shot); } catch { } }
            if (folder != null) { try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true }); } catch { } }
        }

        private static string FirstLine(string s)
        {
            s = s?.Trim(); if (string.IsNullOrEmpty(s)) return null;
            s = s.Split('\n')[0].Trim();
            return s.Length > 60 ? s[..60] + "…" : s;
        }

        private Border Field(Control c)
        {
            c.Background = Brushes.Transparent; c.Foreground = Foreground; c.BorderThickness = new Thickness(0); c.Padding = new Thickness(10, 8, 10, 8);
            if (c is TextBox tb) tb.CaretBrush = Foreground;
            return new Border { Child = c, CornerRadius = new CornerRadius(10), Background = Res("Field") as Brush, BorderBrush = Res("CardBorder") as Brush, BorderThickness = new Thickness(1) };
        }

        private ControlTemplate ChipTemplate()
        {
            var t = new ControlTemplate(typeof(ToggleButton));
            var b = new FrameworkElementFactory(typeof(Border), "b");
            b.SetValue(Border.CornerRadiusProperty, new CornerRadius(14)); b.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            b.SetValue(Border.BorderBrushProperty, Res("CardBorder") as Brush); b.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            b.SetValue(Border.PaddingProperty, new Thickness(12, 5, 12, 5));
            b.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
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

    /// <summary>The bug report's parts: the anonymised log, the issue text, the folder with the files.</summary>
    public static class BugReport
    {
        private static readonly string[] VideoExt = { "mp4", "mkv", "avi", "mov", "wmv", "m4v", "webm", "ts", "m2ts", "srt", "vtt" };

        /// <summary>The last lines of the Hub's log with personal details taken out.</summary>
        public static string AnonymisedLog(int lines = 300)
        {
            try
            {
                string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "hub.log");
                if (!File.Exists(file)) return "";
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs);
                var all = sr.ReadToEnd().Replace("\r\n", "\n").Split('\n');
                return Anonymise(string.Join("\n", all.TakeLast(lines)));
            }
            catch (Exception ex) { return "(log not readable: " + ex.Message + ")"; }
        }

        /// <summary>
        /// Takes out what could identify someone: the profile folder and user name, the PC name, e-mail addresses, keys and
        /// tokens, the path and query of links (the site stays), video and subtitle file names, network shares.
        /// </summary>
        public static string Anonymise(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            // whole video paths first (folder names like "Holiday 2024" go too), while the drive letter still marks them
            string ext = string.Join("|", VideoExt);
            s = Regex.Replace(s, @"(?i)(?:[A-Za-z]:\\|\\\\)[^""|<>\n]*?\.(" + ext + @")\b", "<video>.$1");
            s = SessionFeedback.Clean(s);
            string pc = Environment.MachineName;
            if (pc.Length >= 3) s = Regex.Replace(s, Regex.Escape(pc), "<pc>", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", "<e-mail>");
            s = Regex.Replace(s, @"(?i)\b(api[_-]?key|apikey|token|access[_-]?token|password|passwd|secret|authorization)(\s*[=:]\s*)(""[^""]*""|\S+)", "$1$2<hidden>");
            s = Regex.Replace(s, @"(?i)\bBearer\s+\S+", "Bearer <hidden>");
            s = Regex.Replace(s, @"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_.-]+", "<hidden>");          // JWTs (TMDB v4 tokens …)
            s = Regex.Replace(s, @"(https?://[^/\s""']+)[^\s""']*", m => m.Groups[1].Value + (m.Value.Length > m.Groups[1].Value.Length ? "/…" : ""));
            s = Regex.Replace(s, @"(?i)[^\s""'\\/|<>:]+\.(" + ext + @")\b", m => m.Value.StartsWith("<video>") ? m.Value : "<video>." + m.Groups[1].Value);
            s = Regex.Replace(s, @"\\\\[^\\\s]+\\[^\\\s]+", "<share>");
            return s;
        }

        /// <summary>Check (OdySeeHub.exe --log-test): made-up personal lines and the real log, anonymised, into %TEMP%\odysee-log-test.txt.</summary>
        public static void SelfTest()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var sample = new[]
            {
                home + @"\Videos\Holiday 2024\our_wedding.mkv played",
                "mail jane.doe@example.com",
                "api_key=abcdef1234567890 token: xyz Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.abc",
                "open https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=10",
                @"file D:\Filme\Avatar (2009) [3D HSBS].mkv",
                @"share \\nas\private\movies",
                "user " + Environment.UserName + " on " + Environment.MachineName,
                @"game C:\Program Files (x86)\Steam\steamapps\common\Grand Theft Auto V\GTA5.exe",
            };
            var sb = new StringBuilder();
            foreach (var line in sample) sb.AppendLine("IN : " + line).AppendLine("OUT: " + Anonymise(line));
            sb.AppendLine("--- log").AppendLine(AnonymisedLog());
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "odysee-log-test.txt"), sb.ToString());
        }

        public static string Body(List<string> issues, string text, string log, bool screenshot)
        {
            var sb = new StringBuilder();
            if (issues.Count > 0) sb.AppendLine("**Issue:** " + string.Join(", ", issues)).AppendLine();
            if (!string.IsNullOrWhiteSpace(text)) sb.AppendLine(Anonymise(text.Trim())).AppendLine();
            if (screenshot) sb.AppendLine("_Screenshot: paste it here (Ctrl+V)._").AppendLine();
            sb.AppendLine("| | |").AppendLine("|---|---|");
            sb.AppendLine($"| OdySee | {Updater.Current} |");
            sb.AppendLine($"| Windows | {Environment.OSVersion.Version} |");
            sb.AppendLine($"| Language | {Lang.Code} |");
            if (!string.IsNullOrEmpty(log))
            {
                // the end of the log goes into the issue; the full log is in the folder (odysee-log.txt) to drag in
                var tail = log.Split('\n').TakeLast(60);
                sb.AppendLine().AppendLine("<details><summary>Log (end; the full log is attached as odysee-log.txt)</summary>").AppendLine().AppendLine("```").AppendLine(string.Join("\n", tail)).AppendLine("```").AppendLine("</details>");
            }
            return sb.ToString();
        }

        public static void Open(string title, string body) => SessionFeedback.OpenIssue(title, body, "bug");

        /// <summary>Saves the screenshot and the log into %LOCALAPPDATA%\OdySee\reports\&lt;time&gt; (null when there is nothing to save).</summary>
        public static string SaveFolder(BitmapSource shot, string log)
        {
            if (shot == null && string.IsNullOrEmpty(log)) return null;
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "reports", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
                Directory.CreateDirectory(dir);
                if (shot != null)
                {
                    var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(shot));
                    using var f = File.Create(Path.Combine(dir, "screenshot.png")); enc.Save(f);
                }
                if (!string.IsNullOrEmpty(log)) File.WriteAllText(Path.Combine(dir, "odysee-log.txt"), log);
                return dir;
            }
            catch { return null; }
        }

        /// <summary>The OdySee window as it is on screen right now (before the report window opens over it).</summary>
        public static BitmapSource CaptureWindow(Window w)
        {
            try
            {
                var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                if (h == IntPtr.Zero || !GetWindowRect(h, out var r) || r.R - r.L < 50 || r.B - r.T < 50) return null;
                using var bmp = new System.Drawing.Bitmap(r.R - r.L, r.B - r.T);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.L, r.T, 0, 0, bmp.Size);
                var hb = bmp.GetHbitmap();
                try
                {
                    var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(hb, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze(); return src;
                }
                finally { DeleteObject(hb); }
            }
            catch { return null; }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
    }
}
