using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace OdySee.HubApp
{
    /// <summary>
    /// Blu-ray / DVD in the drive: shown on the start page with its title and cover (from the disc's own metadata,
    /// BDMV\META\DL). Discs without copy protection play in OdySee's 3D player; protected discs (AACS — OdySee does not and
    /// may not remove that) open in the installed Blu-ray player. 3D Blu-rays are recognised (SSIF streams), but their MVC
    /// video cannot be decoded by Windows, so they also go to the installed player.
    /// </summary>
    public partial class MainWindow
    {
        public sealed class DiscInfo
        {
            public string Drive, Title, Cover, MainFile;
            public bool BluRay, Dvd, ThreeD, Protected;
            public string Kind => (ThreeD ? "3D Blu-ray" : BluRay ? "Blu-ray" : "DVD") + (Protected ? Lang.T(" · copy-protected") : "");
        }

        private readonly DispatcherTimer _discTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        private DiscInfo _disc;
        private string _discSig;

        private void InitDisc()
        {
            _discTimer.Tick += async (_, __) => await CheckDiscAsync();
            _discTimer.Start();
            _ = CheckDiscAsync();
        }

        private async Task CheckDiscAsync()
        {
            DiscInfo d = null;
            try { d = await Task.Run(ReadDisc); } catch { }
            string sig = d == null ? "" : d.Drive + d.Title;
            if (sig == _discSig) return;
            _discSig = sig; _disc = d;
            ShowDisc();
            if (d != null) Log($"disc: {d.Kind} “{d.Title}” in {d.Drive}");
        }

        private static DiscInfo ReadDisc()
        {
            foreach (var drv in DriveInfo.GetDrives())
            {
                if (drv.DriveType != DriveType.CDRom || !drv.IsReady) continue;
                string root = drv.RootDirectory.FullName, bdmv = Path.Combine(root, "BDMV");
                var d = new DiscInfo { Drive = root };
                if (Directory.Exists(bdmv))
                {
                    d.BluRay = true;
                    d.ThreeD = Directory.Exists(Path.Combine(bdmv, "STREAM", "SSIF"));
                    d.Protected = Directory.Exists(Path.Combine(root, "AACS")) || Directory.Exists(Path.Combine(root, "MAKEMKV"));
                    // title and cover from the disc's metadata (bdmt_xxx.xml + the jpg next to it)
                    string meta = Path.Combine(bdmv, "META", "DL");
                    if (Directory.Exists(meta))
                    {
                        var xml = Directory.EnumerateFiles(meta, "bdmt_*.xml").OrderBy(f => f.EndsWith("_eng.xml") ? 0 : f.EndsWith("_deu.xml") ? 1 : 2).FirstOrDefault();
                        if (xml != null) { var m = Regex.Match(File.ReadAllText(xml), @"<di:name>([^<]+)</di:name>"); if (m.Success) d.Title = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim()); }
                        d.Cover = Directory.EnumerateFiles(meta, "*.jpg").OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
                    }
                    // main feature of an unprotected disc: the biggest stream
                    string streams = Path.Combine(bdmv, "STREAM");
                    if (!d.Protected && Directory.Exists(streams))
                        d.MainFile = Directory.EnumerateFiles(streams, "*.m2ts").OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
                }
                else if (Directory.Exists(Path.Combine(root, "VIDEO_TS")))
                {
                    d.Dvd = true;
                    d.Protected = true;   // most film DVDs are CSS-protected: the installed player handles them
                }
                else continue;
                if (string.IsNullOrWhiteSpace(d.Title)) d.Title = string.IsNullOrWhiteSpace(drv.VolumeLabel) ? Lang.T("Disc") : PrettyLabel(drv.VolumeLabel);
                return d;
            }
            return null;
        }

        /// <summary>"THE_MATRIX_3D" -> "The Matrix 3D".</summary>
        private static string PrettyLabel(string label)
        {
            var words = label.Replace('_', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(w => w.Length > 3 || !w.All(char.IsLetter) ? char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant() : w.ToUpperInvariant());
            return string.Join(" ", words);
        }

        private void ShowDisc()
        {
            var d = _disc;
            CardDisc.Visibility = d == null ? Visibility.Collapsed : Visibility.Visible;
            if (d == null) return;
            TxtDiscTitle.Text = d.Title;
            TxtDiscKind.Text = d.Kind + " · " + d.Drive.TrimEnd('\\');
            TxtDiscHint.Text = d.MainFile != null ? Lang.T("Plays in OdySee's 3D player (2D films with the depth AI).")
                : d.ThreeD ? Lang.T("3D Blu-rays use MVC video, which Windows cannot decode: it opens in your Blu-ray player.")
                : d.Protected ? Lang.T("Copy-protected: it opens in your installed Blu-ray / DVD player (OdySee does not remove copy protection).")
                : Lang.T("No playable film found on the disc.");
            BtnDiscPlay.Content = d.MainFile != null ? Lang.T("View in 3D") : Lang.T("Open in Blu-ray player");
            ImgDiscCover.Source = null;
            if (d.Cover != null)
                try { var bi = new BitmapImage(); bi.BeginInit(); bi.UriSource = new Uri(d.Cover); bi.DecodePixelHeight = 300; bi.CacheOption = BitmapCacheOption.OnLoad; bi.EndInit(); bi.Freeze(); ImgDiscCover.Source = bi; }
                catch { }
        }

        private void DiscPlay_Click(object sender, RoutedEventArgs e)
        {
            var d = _disc; if (d == null) return;
            if (d.MainFile != null) { NavigateTo("PagePlayer"); PlaySource(d.MainFile); return; }
            // the drive's registered handler (PowerDVD, VLC …) through the shell
            try { Process.Start(new ProcessStartInfo(d.Drive) { UseShellExecute = true, Verb = "play" }); }
            catch
            {
                try { Process.Start(new ProcessStartInfo(d.Drive) { UseShellExecute = true }); }
                catch (Exception ex) { Log("disc: no player opened the disc (" + ex.Message + "); install a Blu-ray player such as PowerDVD"); }
            }
        }

        private void DiscEject_Click(object sender, RoutedEventArgs e)
        {
            var d = _disc; if (d == null) return;
            try
            {
                // Shell "Eject" on the drive (no admin rights needed)
                var shell = Type.GetTypeFromProgID("Shell.Application");
                dynamic sh = Activator.CreateInstance(shell);
                sh.NameSpace(17).ParseName(d.Drive.TrimEnd('\\')).InvokeVerb("Eject");
            }
            catch (Exception ex) { Log("disc: eject failed: " + ex.Message); }
        }
    }
}
