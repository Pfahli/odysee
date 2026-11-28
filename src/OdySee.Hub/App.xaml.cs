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
        int r = Array.IndexOf(e.Args, "--render-hands");
        if (r >= 0 && r + 1 < e.Args.Length) { HandArt.RenderSheet(e.Args[r + 1]); Shutdown(); return; } // debug: hand model sheet
        int g = Array.IndexOf(e.Args, "--render-glyphs");
        if (g >= 0 && g + 2 < e.Args.Length) { RenderGlyphs(e.Args[g + 1], e.Args[g + 2]); Shutdown(); return; } // debug: icon check
        // demo mode (screenshots): placeholder libraries, built once before the window loads them
        if (Demo.On) Demo.Prepare(HubConfig.Load().TmdbApiKey, s => System.Diagnostics.Debug.WriteLine(s));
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

