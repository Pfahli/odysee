using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OdySee.HubApp
{
    /// <summary>
    /// Sends reports to the OdySee report relay (a Cloudflare Worker, src/OdySee.ReportRelay), which files them as GitHub
    /// issues: no GitHub account needed, and screenshots and logs go along as files. Without a relay address the reports open
    /// in the browser as before. Address: HubConfig.ReportRelayUrl, else <see cref="DefaultUrl"/>, for tests ODYSEE_RELAY.
    /// </summary>
    public static class ReportRelay
    {
        /// <summary>The project's relay (set once it is deployed); empty: reports open on GitHub in the browser.</summary>
        public const string DefaultUrl = "https://odysee-report-relay.odysee-hub.workers.dev";

        public sealed record Attachment(string Name, string ContentType, byte[] Data);

        public static string Url
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("ODYSEE_RELAY");
                if (!string.IsNullOrWhiteSpace(env)) return env.TrimEnd('/');
                string cfg = HubConfig.Load().ReportRelayUrl;
                return (string.IsNullOrWhiteSpace(cfg) ? DefaultUrl : cfg).TrimEnd('/');
            }
        }

        public static bool Available => !string.IsNullOrEmpty(Url);

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

        /// <summary>Sends a report; returns the issue's address. Throws with a message for the user when it fails.</summary>
        public static async Task<string> SendAsync(string kind, string title, string body, IEnumerable<Attachment> files = null)
        {
            var payload = new
            {
                kind, title, body,
                attachments = files?.Where(f => f?.Data != null).Select(f => new { name = f.Name, contentType = f.ContentType, data = System.Convert.ToBase64String(f.Data) }).ToArray(),
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, Url + "/report") { Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json") };
            req.Headers.UserAgent.ParseAdd("OdySee/" + Updater.Current);
            using var res = await Http.SendAsync(req);
            string text = await res.Content.ReadAsStringAsync();
            string Field(string n) { try { using var d = JsonDocument.Parse(text); return d.RootElement.TryGetProperty(n, out var v) ? v.ToString() : null; } catch { return null; } }
            if (!res.IsSuccessStatusCode) throw new InvalidOperationException(Field("error") ?? $"{(int)res.StatusCode} {res.ReasonPhrase}");
            return Field("url") ?? throw new InvalidOperationException("no answer from the relay");
        }

        /// <summary>A screenshot as JPEG, at most 1600 px wide (keeps the report small).</summary>
        public static byte[] Jpeg(BitmapSource src)
        {
            if (src == null) return null;
            BitmapSource s = src;
            if (src.PixelWidth > 1600) { double k = 1600.0 / src.PixelWidth; s = new TransformedBitmap(src, new ScaleTransform(k, k)); }
            var enc = new JpegBitmapEncoder { QualityLevel = 85 };
            enc.Frames.Add(BitmapFrame.Create(s));
            using var ms = new MemoryStream(); enc.Save(ms); return ms.ToArray();
        }

        /// <summary>The window's content after sending: thanks and a link to the issue (or the error with the browser as the way out).</summary>
        public static void ShowResult(Window w, string url, string error, Action openInBrowser)
        {
            object Res(string k) => w.TryFindResource(k) ?? Application.Current?.TryFindResource(k);
            var root = new StackPanel { Margin = new Thickness(28, 26, 28, 24) };
            root.Children.Add(new TextBlock { Text = Lang.T(error == null ? "Thank you!" : "Not sent"), FontSize = 24, FontWeight = FontWeights.Bold, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), Margin = new Thickness(0, 0, 0, 8) });
            root.Children.Add(new TextBlock
            {
                Text = error == null ? Lang.T("Your report is on GitHub now. You can follow it there, no account needed.")
                                     : Lang.T("The report could not be sent: ") + error,
                Style = Res("Hint") as Style, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18),
            });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var close = new Button { Content = Lang.T("Close"), Style = Res("GhostButton") as Style, MinWidth = 110, Margin = new Thickness(0, 0, 10, 0) };
            close.Click += (_, _) => w.Close();
            buttons.Children.Add(close);
            var main = new Button { Content = Lang.T(error == null ? "Show the report" : "Open on GitHub instead"), Style = Res("AccentButton") as Style, MinWidth = 170 };
            main.Click += (_, _) =>
            {
                if (error == null) { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { } }
                else openInBrowser?.Invoke();
                w.Close();
            };
            buttons.Children.Add(main);
            root.Children.Add(buttons);
            w.Content = root;
        }

        /// <summary>While sending: the window's buttons off and "Sending …" on the main one.</summary>
        public static void Busy(Button main, IEnumerable<Button> others)
        {
            main.IsEnabled = false; main.Content = Lang.T("Sending …");
            foreach (var b in others) b.IsEnabled = false;
        }
    }
}
