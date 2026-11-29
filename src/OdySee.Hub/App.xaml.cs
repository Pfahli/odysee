using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace OdySee.HubApp;

public partial class App : Application
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr LoadLibraryW(string path);

    /// <summary>
    /// LeiaSR ships an old Visual C++ runtime (14.16) next to its DLLs; once the hub loads LeiaSR, that msvcp140.dll is in
    /// the process and ONNX Runtime 1.24 fails to initialise (0x8007045A, "DLL initialization routine failed").
    /// Loading the system runtime first makes every later "MSVCP140.dll" bind to it (it is backward compatible).
    /// </summary>
    private static void PreloadSystemVcRuntime()
    {
        string sys = Environment.SystemDirectory;
        foreach (var dll in new[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "msvcp140_1.dll", "msvcp140_2.dll", "concrt140.dll" })
        {
            string f = System.IO.Path.Combine(sys, dll);
            if (System.IO.File.Exists(f)) LoadLibraryW(f);
        }
    }

    /// <summary>--play-game "title": the game to start once the library is scanned (--play is the player's video).</summary>
    public static string PlayOnStart, PlayModeOnStart;

    protected override void OnStartup(StartupEventArgs e)
    {
        PreloadSystemVcRuntime();
        Lang.Init(HubConfig.Load().Language);                                   // the UI language, before any window is built
#if HAS_ONNX
        OdySee.Convert.Native.SystemCursor.RestoreIfLeftHidden(); // a previous run may have hidden the mouse pointer and crashed
#endif
        // Software rendering by default: on this test machine the GPU path left the window blank (remote/locked session).
        // A settings app does not need GPU composition. "--gpu-render" or ODYSEE_GPU_RENDER=1 opts back in.
        bool gpu = e.Args.Contains("--gpu-render") || Environment.GetEnvironmentVariable("ODYSEE_GPU_RENDER") == "1";
        if (!gpu) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        int pl = Array.IndexOf(e.Args, "--play-game");
        if (pl >= 0 && pl + 1 < e.Args.Length) PlayOnStart = e.Args[pl + 1];   // start this game after the library scan (MainWindow.PlayFromCommandLine)
        int pm = Array.IndexOf(e.Args, "--mode");
        if (pm >= 0 && pm + 1 < e.Args.Length) PlayModeOnStart = e.Args[pm + 1];   // with --play-game: the layer to use (part of its label in the list)
        int r = Array.IndexOf(e.Args, "--render-hands");
        if (r >= 0 && r + 1 < e.Args.Length) { HandArt.RenderSheet(e.Args[r + 1]); Shutdown(); return; } // debug: hand model sheet
        int g = Array.IndexOf(e.Args, "--render-glyphs");
        if (g >= 0 && g + 2 < e.Args.Length) { RenderGlyphs(e.Args[g + 1], e.Args[g + 2]); Shutdown(); return; } // debug: icon check
        // demo mode (screenshots): placeholder libraries, built once before the window loads them
        if (Demo.On) Demo.Prepare(HubConfig.Load().TmdbApiKey, s => System.Diagnostics.Debug.WriteLine(s));
        if (e.Args.Contains("--start-test"))
        {
            base.OnStartup(e); ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var t = new GameStartToast("Grand Theft Auto V Legacy", null, @"C:\\nothing\\NoSuchGame.exe", true, Lang.T("the Rockstar Games Launcher"), Lang.T("Story Mode only: BattlEye is off while 3D runs, GTA Online is not available"));
            t.Show(); t.LoadCover("271590");
            var steps = new[] { (1500, "VK3D installed into C:\\Games (3 changes)"), (3000, "display 3D: requested"), (4500, "starting C:\\Games\\PlayGTAV.exe (it starts GTA5.exe)") };
            foreach (var (ms, line) in steps) { var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) }; timer.Tick += (_, _) => { timer.Stop(); t.OnLog(line); }; timer.Start(); }
            var end = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) }; end.Tick += (_, _) => Shutdown(); end.Start();
            return;
        }
        if (e.Args.Contains("--panel-test"))   // check: the 3D panel's convergence field; writes %TEMP%odysee-panel-test.txt every second
        {
            base.OnStartup(e); ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var gp = new GamePanel(); gp.ShowTest();
            var tick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; int n = 0;
            tick.Tick += (_, _) => { System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "odysee-panel-test.txt"), gp.TestState); if (++n > 40) Shutdown(); };
            tick.Start();
            return;
        }
        if (e.Args.Contains("--usb-test")) { base.OnStartup(e); ShutdownMode = ShutdownMode.OnExplicitShutdown; var u = new UsbWarningWindow("Switch 3D"); u.ShowDialog(); System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "odysee-usb-test.txt"), u.Result.ToString()); Shutdown(); return; }   // check: the USB warning window
        if (e.Args.Contains("--sounds-test")) { OdySee.Convert.UiSounds.Export(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "odysee-sounds")); Shutdown(); return; }   // check: the navigation sounds as WAV files
        if (e.Args.Contains("--log-test")) { BugReport.SelfTest(); Shutdown(); return; }   // check: writes %TEMP%\odysee-log-test.txt
        if (e.Args.Contains("--setup-test"))                                     // check: the setup's preparing step with simulated progress
        {
            base.OnStartup(e);
            var w = new OnboardingWindow(new[] { @"D:\Films" }, "key", 0);
            string[] titles = { "Avatar (2009)", "Gravity (2013)", "Life of Pi (2012)", "Hugo (2011)", "TRON: Legacy (2010)", "Up (2009)", "Coraline (2009)", "Dune (2021)" };
            w.Prepare = async (c, report) =>
            {
                report("Scanning your movie folders and fetching posters (TMDB)", 0, null);
                for (int i = 0; i < 40; i++) { w.ShowDetail("match", i, 40, titles[i % titles.Length]); report(null, i / 40.0 * 0.75 / 3, null); await Task.Delay(400); }
                for (int i = 0; i < 30; i++) { w.ShowDetail("images", i, 30, titles[i % titles.Length]); report(null, (0.75 + i / 30.0 * 0.25) / 3, null); await Task.Delay(150); }
                report(null, -1, true);
                report("Finding your installed games", 1 / 3.0, null); await Task.Delay(1500); report(null, -1, true);
            };
            ShutdownMode = ShutdownMode.OnExplicitShutdown;                    // only this window, not the Hub
            w.Loaded += (_, _) => w.StartAtPrepare();
            w.ShowDialog(); Shutdown(); return;
        }
        int ft = Array.IndexOf(e.Args, "--feedback-test");
        if (ft >= 0)
        {
            base.OnStartup(e);
            bool crashTest = ft + 1 < e.Args.Length && e.Args[ft + 1] == "crash";
            var sample = new GameSessionResult { Title = "Red Dead Redemption 2", Key = "Steam:1174180", StoreId = "1174180", Exe = @"C:\Games\RDR2\RDR2.exe", Layer = "VK3D", Mode = "Vk3d", Start = DateTime.Now.AddMinutes(-42), End = DateTime.Now, ExitCode = crashTest ? unchecked((int)0xC0000005) : 0 };
            sample.Log.AddRange(new[] { "12:00:01 VK3D installed into C:\\Games\\RDR2 (3 changes, journal kept for restore)", "12:00:05 display 3D: on", "12:00:05 starting C:\\Games\\RDR2\\PlayRDR2.exe" });
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var crashInfo = crashTest ? SessionFeedback.Detect(sample) : null;
            System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "odysee-feedback-test.md"), SessionFeedback.Report(sample, crashInfo, crashTest ? 0 : 4, new[] { "Flicker" }, "test description"));
            new FeedbackWindow(sample, crashInfo).ShowDialog();
            Shutdown(); return;
        }
        base.OnStartup(e);
    }

    private static void RenderGlyphs(string file, string list)
    {
        var panel = new System.Windows.Controls.WrapPanel { Width = 1400, Background = new SolidColorBrush(Color.FromRgb(11, 13, 17)) };
        foreach (var item in list.Split(','))
        {
            string glyph = item.StartsWith("U+") ? char.ConvertFromUtf32(System.Convert.ToInt32(item.Substring(2), 16)) : ((char)System.Convert.ToInt32(item, 16)).ToString();
            var sp = new System.Windows.Controls.StackPanel { Width = 100, Margin = new Thickness(4) };
            sp.Children.Add(new System.Windows.Controls.TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets, Segoe UI Symbol, Segoe UI Emoji"), FontSize = 30, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center });
            sp.Children.Add(new System.Windows.Controls.TextBlock { Text = item, Foreground = Brushes.Gray, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center });
            panel.Children.Add(sp);
        }
        panel.Measure(new Size(1400, double.PositiveInfinity)); panel.Arrange(new Rect(panel.DesiredSize));
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)panel.ActualWidth, (int)panel.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(panel);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var fs = System.IO.File.Create(file); enc.Save(fs);
    }
}

