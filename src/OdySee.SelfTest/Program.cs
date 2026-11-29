using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using OdySee.Bus;
using OdySee.Ddc;
using OdySee.Emulation;
using OdySee.Proxy;
using OdySee.Usb;

// Dependency-free self tests (no NuGet needed). Exit code = number of failures.
int failures = 0, passes = 0;
void Check(string name, bool ok, string detail = null)
{
    if (ok) { passes++; Console.WriteLine("  PASS " + name); }
    else { failures++; Console.WriteLine("  FAIL " + name + (detail != null ? " :: " + detail : "")); }
}

Console.WriteLine("Framing");
{
    string f = Framing.Encode(7, "PC2MON:CMD:Set3dFlag 1");
    Check("encode format", f == "[BEGIN(7):LEN(22)] PC2MON:CMD:Set3dFlag 1 [END(7)]", f);
    var d = Framing.DecodeAll("garbage" + f + Framing.Encode(8, "MON2PC:RESPONSE:3D_Flag 1"));
    Check("decode two frames w/ leading garbage", d.Count == 2 && d[0].Payload == "PC2MON:CMD:Set3dFlag 1" && d[1].Id == 8);
    Check("reject id mismatch", Framing.DecodeAll("[BEGIN(1):LEN(3)] abc [END(2)]").Count == 0);
    bool threw = false; try { Framing.Encode(1, new string('x', 600)); } catch (ArgumentException) { threw = true; }
    Check("oversize rejected", threw);
}

Console.WriteLine("MTK SCSI command builders");
{
    Check("status CDB", BitConverter.ToString(MtkCommands.GetStatusCdb()) == "E9-60-00-00-00-00-00-00-02-00-00-00-00-00-00-00");
    Check("set3D CDB", BitConverter.ToString(MtkCommands.Set3DCdb()) == "E9-61-00-00-00-00-00-00-02-00-00-00-00-00-00-00");
    var d = MtkCommands.Set3DData(true);
    Check("set3D data", d.Length == 512 && d[0] == 1 && d[1] == 0 && d[4] == 0xD2 && d.Skip(5).All(b => b == 0));
    var raw = new byte[512]; raw[0] = 1; raw[2] = 1; raw[3] = 1; raw[4] = 0x00; raw[5] = 0x00; raw[6] = 0x01; raw[7] = 0x02; raw[8] = 1;
    var s = MtkStatus.Parse(raw);
    Check("status parse", s.PipOn && !s.PivotOn && s.CurrentSourceSupports3D && s.ThreeDOn && s.LatestNotificationId == 0x0102 && s.FirmwareUpdatePending, s.ToString());
}

Console.WriteLine("DDC/CI capability parser (string from firmware M-F9027GCZA)");
{
    const string caps = "(prot(monitor)type(lcd)MStarcmds(01 02 03 07 0C E3 F3)vcp(02 04 05 08 10 12 14(05 08 0B 0C) 16 18 1A 52 60( 11 12 0F) AC AE B2 B6 C6 C8 C9 D6(01 04 05) DC(00 02 03 05 ) DF FD)mccs_ver(2.1)mswhql(1))";
    var c = Capabilities.Parse(caps);
    Check("sections", c.Sections.ContainsKey("prot") && c.Sections["mccs_ver"] == "2.1");
    Check("vcp count", c.VcpCodes.Count == 23, "got " + c.VcpCodes.Count);
    Check("input values", c.VcpCodes[0x60].SequenceEqual(new byte[] { 0x11, 0x12, 0x0F }));
    Check("picture modes", c.VcpCodes[0xDC].SequenceEqual(new byte[] { 0x00, 0x02, 0x03, 0x05 }));
    Check("cmds (MStar)", c.Commands.Contains(0xE3) && c.Commands.Contains(0xF3));
}

Console.WriteLine("Shared-memory bus (isolated bus name)");
{
    string bus = "OdySeeTest" + Environment.ProcessId;
    using (var a = new BusNode(bus, "TA" + Environment.ProcessId))
    using (var b = new BusNode(bus, "TB" + Environment.ProcessId))
    {
        Check("registry lists both", a.Registry.Nodes.Contains(b.Name) && b.Registry.Nodes.Contains(a.Name));
        a.Broadcast("hello");
        var m = b.Inbox.Dequeue(1000);
        Check("broadcast delivered", m != null && System.Text.Encoding.ASCII.GetString(m) == "hello");
        Check("not echoed to self", a.Inbox.Dequeue(100) == null);
        for (int i = 0; i < 40; i++) BusNode.SendTo(b.Name, "m" + i);
        Check("ring capped at 32", b.Inbox.Count == 32, "count=" + b.Inbox.Count);
        var first = b.Inbox.Dequeue(100);
        Check("oldest overwritten", first != null && System.Text.Encoding.ASCII.GetString(first) == "m8", first == null ? "null" : System.Text.Encoding.ASCII.GetString(first));
    }
}

Console.WriteLine("ProxyClient <-> ProxyEmulator round-trip (isolated bus)");
{
    string bus = "OdySeeEmu" + Environment.ProcessId;
    var log = new List<string>();
    using (var emu = new ProxyEmulator(bus))
    using (var cli = new ProxyClient("OdySeeTestClient", bus))
    {
        emu.Log += l => { lock (log) log.Add(l); };
        Check("proxy ready", cli.CheckProxyAsync().Result);
        Check("device ready", cli.CheckDeviceAsync().Result == true);
        Check("3D initially off", cli.Get3DAsync().Result == false);
        Check("set 3D on", cli.Set3DAsync(true).Result == true);
        Check("state tracks 3D", cli.State.ThreeD == true);
        var gotPivot = new ManualResetEventSlim();
        cli.MessageReceived += e => { if (e.Kind == ProxyEventKind.Pivot) gotPivot.Set(); };
        emu.SimulatePivot(true);
        Check("pivot notification", gotPivot.Wait(1000) && cli.State.Pivot == true);
        emu.SimulatePowerOff();
        Thread.Sleep(300);
        Check("power off tracked", cli.State.UsbPresent == false);
        Check("set3D with device gone returns null", cli.Set3DAsync(false, 600).Result == null);
    }
}

Console.WriteLine("Games: VDF + Steam scanner (fake library)");
string tmp = Path.Combine(Path.GetTempPath(), "odysee-test-" + Environment.ProcessId);
if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
{
    var v = OdySee.Games.Library.Vdf.Parse("\"libraryfolders\"\n{\n \"0\"\n {\n  \"path\"  \"D:\\\\Games\\\\Steam\"\n  \"apps\" { \"620\" \"123\" }\n }\n}");
    Check("vdf nested + escapes", v.Obj("libraryfolders")?.Obj("0")?.Str("path") == @"D:\Games\Steam");
    string steam = Path.Combine(tmp, "steam"); string apps = Path.Combine(steam, "steamapps");
    Directory.CreateDirectory(Path.Combine(apps, "common", "Portal 2"));
    File.WriteAllText(Path.Combine(apps, "libraryfolders.vdf"), "\"libraryfolders\" { \"0\" { \"path\" \"" + steam.Replace("\\", "\\\\") + "\" } }");
    File.WriteAllText(Path.Combine(apps, "appmanifest_620.acf"), "\"AppState\" { \"appid\" \"620\" \"name\" \"Portal 2\" \"installdir\" \"Portal 2\" }");
    var games = new OdySee.Games.Library.SteamScanner { SteamRootOverride = steam }.Scan().ToList();
    Check("steam scan finds game once", games.Count == 1 && games[0].Title == "Portal 2" && games[0].StoreId == "620", string.Join(",", games));
}

Console.WriteLine("Games: INI editor");
{
    string ini = "; header\r\n[Stereo]\r\n;separation = 10\r\nconvergence = 1\r\n[Other]\r\nx=1";
    string o = OdySee.Games.Pipelines.IniEditor.Apply(ini, new() { ["Stereo"] = new() { ["separation"] = "45", ["mode"] = "sr" }, ["New"] = new() { ["a"] = "b" } });
    Check("re-enables commented key", o.Contains("separation = 45") && !o.Contains(";separation"));
    Check("keeps other keys/sections", o.Contains("convergence = 1") && o.Contains("[Other]") && o.Contains("x=1") && o.Contains("; header"));
    Check("adds key in section + new section", o.IndexOf("mode = sr") < o.IndexOf("[Other]") && o.Contains("[New]\r\na = b"));
}

Console.WriteLine("Games: journal + Geo-11/ReShade pipelines (fake game folder)");
{
    string gameDir = Path.Combine(tmp, "game"); Directory.CreateDirectory(gameDir);
    File.WriteAllText(Path.Combine(gameDir, "Game.exe"), "exe");
    File.WriteAllText(Path.Combine(gameDir, "d3d11.dll"), "ORIGINAL");               // must be restored
    string geo = Path.Combine(tmp, "geo11"); Directory.CreateDirectory(Path.Combine(geo, "ShaderFixes"));
    File.WriteAllText(Path.Combine(geo, "d3d11.dll"), "GEO11"); File.WriteAllText(Path.Combine(geo, "d3dx.ini"), "[Stereo]\r\nseparation = 10\r\n[Hunting]\r\n; hunting overlay\r\nhunting=1\r\n");
    File.WriteAllText(Path.Combine(geo, "3DMigoto Loader.exe"), "loader"); File.WriteAllText(Path.Combine(geo, "ShaderFixes", "a.txt"), "fix");
    string fixes = Path.Combine(tmp, "fixes", "mygame"); Directory.CreateDirectory(Path.Combine(fixes, "ShaderFixes"));
    File.WriteAllText(Path.Combine(fixes, "ShaderFixes", "123-ps.txt"), "pixelfix");
    string jroot = Path.Combine(tmp, "journal");
    var game = new OdySee.Games.Library.InstalledGame { Store = OdySee.Games.Library.GameStore.Manual, StoreId = "test", Title = "Test", InstallDir = gameDir };
    var mode = new OdySee.Games.Profiles.StereoMode { Type = OdySee.Games.Profiles.StereoModeType.Geo11, Fix = "mygame",
        IniOverrides = new() { ["Stereo"] = new() { ["separation"] = "45" } } };
    var ctx = new OdySee.Games.Pipelines.PipelineContext { Game = game, Mode = mode, GameExe = Path.Combine(gameDir, "Game.exe"), JournalRoot = jroot,
        Tools = new() { Geo11Dir = geo, Geo11FixLibrary = Path.Combine(tmp, "fixes") }, SrRuntime = new OdySee.Displays.SrRuntimeInfo { BinDir = tmp, Vendor = "test" } };
    var geoP = new OdySee.Games.Pipelines.Geo11Pipeline();
    Check("geo11 check passes", geoP.Check(ctx).Count == 0, string.Join("; ", geoP.Check(ctx)));
    var j = geoP.Prepare(ctx);
    Check("geo11 installed dll", File.ReadAllText(Path.Combine(gameDir, "d3d11.dll")) == "GEO11");
    Check("geo11 skipped loader", !File.Exists(Path.Combine(gameDir, "3DMigoto Loader.exe")));
    Check("geo11 fix + ini override", File.Exists(Path.Combine(gameDir, "ShaderFixes", "123-ps.txt")) && File.ReadAllText(Path.Combine(gameDir, "d3dx.ini")).Contains("separation = 45"));
    var dx = File.ReadAllText(Path.Combine(gameDir, "d3dx.ini"));
    Check("geo11 hunting overlay off", System.Text.RegularExpressions.Regex.IsMatch(dx, @"(?m)^\s*hunting\s*=\s*0\s*$") && !System.Text.RegularExpressions.Regex.IsMatch(dx, @"(?m)^\s*hunting\s*=\s*1"), dx);
    Check("second install blocked while active", Throws(() => OdySee.Games.Pipelines.InstallJournal.Begin(game.Key, "x", jroot)));
    Check("open journal visible for crash recovery", OdySee.Games.Pipelines.InstallJournal.FindOpen(jroot).Count == 1);
    var rec = OdySee.Games.GameSession.RecoverCrashedSessions(null, jroot);
    Check("crash recovery restores", rec.Count == 1 && File.ReadAllText(Path.Combine(gameDir, "d3d11.dll")) == "ORIGINAL"
        && !File.Exists(Path.Combine(gameDir, "d3dx.ini")) && !Directory.Exists(Path.Combine(gameDir, "ShaderFixes")));
    Check("journal removed", OdySee.Games.Pipelines.InstallJournal.FindOpen(jroot).Count == 0);
    Check("game folder pristine", Directory.GetFileSystemEntries(gameDir).Length == 2);
    {
        // a session that was not put back (loader exe in use at the end): the next start of that game puts it back first
        var stale = OdySee.Games.Pipelines.InstallJournal.Begin(game.Key, "geo11", jroot);
        stale.WriteText(Path.Combine(gameDir, "left-over.ini"), "x");
        OdySee.Games.GameSession.RecoverStale(game.Key, jroot, null);
        Check("stale session of the same game put back before the next start", !File.Exists(Path.Combine(gameDir, "left-over.ini")) && OdySee.Games.Pipelines.InstallJournal.FindOpen(jroot).Count == 0);
    }

    // GTA V under BattlEye: Story Mode only, -nobattleye in commandline.txt for the session, put back afterwards
    OdySee.Games.Pipelines.GtaSettings.DocumentsOverride = Path.Combine(tmp, "documents");   // never the user's own GTA V settings
    string gta = Path.Combine(tmp, "gta"); Directory.CreateDirectory(Path.Combine(gta, "BattlEye"));
    foreach (var n in new[] { "GTA5.exe", "PlayGTAV.exe", "GTA5_BE.exe" }) File.WriteAllText(Path.Combine(gta, n), "exe");
    File.WriteAllText(Path.Combine(gta, "commandline.txt"), "  -ignoreDifferentVideoCard\r\n");
    Check("story mode: GTA V under BattlEye", OdySee.Games.Compatibility.StoryMode.Applies(Path.Combine(gta, "GTA5.exe")));
    Check("story mode: not other games", !OdySee.Games.Compatibility.StoryMode.Applies(Path.Combine(gameDir, "Game.exe")));
    Check("BattlEye blocks DLLs", OdySee.Games.Compatibility.AntiCheat.BlocksDlls(OdySee.Games.Compatibility.AntiCheat.Detect(Path.Combine(gta, "GTA5.exe"))));
    const string gtaXml = "<Settings>\r\n  <video>\r\n    <AdapterIndex value=\"0\" />\r\n    <OutputIndex value=\"1\" />\r\n    <ScreenWidth value=\"3440\" />\r\n    <ScreenHeight value=\"1440\" />\r\n    <RefreshRate value=\"72\" />\r\n    <Windowed value=\"0\" />\r\n  </video>\r\n</Settings>\r\n";
    var (gx, gch) = OdySee.Games.Pipelines.GtaSettings.Apply(gtaXml, 3840, 2160, 165, 0, 0);
    Check("GTA V settings: Odyssey mode written", gx.Contains("<ScreenWidth value=\"3840\" />") && gx.Contains("<ScreenHeight value=\"2160\" />") && gx.Contains("<RefreshRate value=\"165\" />") && gx.Contains("<OutputIndex value=\"0\" />") && gch.Count == 4, string.Join(", ", gch));
    Check("GTA V settings: other values kept", gx.Contains("<Windowed value=\"0\" />") && gx.Contains("<AdapterIndex value=\"0\" />"));
    var gs = OdySee.Games.Pipelines.GtaSettings.ForStereoSession(gtaXml.Replace("<Windowed value=\"0\" />", "<Windowed value=\"2\" />").Replace("</video>", "  <Stereo value=\"0\" />\r\n  </video>"), 3840, 2160, 165, 0, 0);
    Check("GTA V 3D session: stereo option on, exclusive full screen, Odyssey mode", gs.Contains("<Stereo value=\"1\" />") && gs.Contains("<Windowed value=\"0\" />") && gs.Contains("<ScreenWidth value=\"3840\" />"), gs);
    Check("GTA V settings: nothing to do when right", OdySee.Games.Pipelines.GtaSettings.Apply(gx, 3840, 2160, 165, 0, 0).changes.Count == 0);
    { var od = OdySee.Displays.OdysseyMode.Device(); string odName = od ?? "(none)"; Console.WriteLine($"  info: Odyssey on {odName}, mode {OdySee.Displays.OdysseyMode.Mode(od)}, DirectX (adapter, output) {OdySee.Displays.OdysseyMode.OutputIndex(od)}"); }
    // loading OdySee's weaver into a running program (GTA V ignores dxgi.dll next to it): a ping we start ourselves, ended by pid
    {
        string built = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\OdySee.Layer\bin\x64\dxgi.dll"));
        if (File.Exists(built))
        {
            string injDir = Path.Combine(tmp, "inject"); Directory.CreateDirectory(injDir);
            string injDll = Path.Combine(injDir, "OdySeeLayer.dll"); File.Copy(built, injDll, true);
            var ping = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping", "-n 30 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            try
            {
                Thread.Sleep(700);
                string why = OdySee.Games.Pipelines.GameInjector.Inject(ping.Id, injDll);
                Thread.Sleep(1500);   // its own start-up thread
                ping.Refresh();
                bool loaded = ping.Modules.Cast<System.Diagnostics.ProcessModule>().Any(m => string.Equals(m.FileName, injDll, StringComparison.OrdinalIgnoreCase));
                Check("injector: weaver loaded into a running program", why == null && loaded, why ?? "not in the module list");
                string lg = Path.Combine(injDir, "OdySeeLayer-PING.log");
                if (!File.Exists(lg)) lg = Directory.GetFiles(injDir, "OdySeeLayer-*.log").FirstOrDefault() ?? lg;
                string lt = ""; if (File.Exists(lg)) { using var fsr = new FileStream(lg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); lt = new StreamReader(fsr).ReadToEnd(); }
                Check("injector: weaver started on its own and hooked DXGI", lt.Contains("loaded into the game as") && !lt.Contains("could not create a DXGI factory"), lt);
            }
            finally { try { ping.Kill(); ping.WaitForExit(3000); } catch { } ping.Dispose(); }
        }
        else Console.WriteLine("  info: layer not built, injector test skipped");
    }
    var gtaGame = new OdySee.Games.Library.InstalledGame { Store = OdySee.Games.Library.GameStore.Manual, StoreId = "gta", Title = "GTA", InstallDir = gta };
    var gctx = new OdySee.Games.Pipelines.PipelineContext { Game = gtaGame, Mode = mode, GameExe = Path.Combine(gta, "GTA5.exe"), JournalRoot = jroot };
    var gj = OdySee.Games.Pipelines.InstallJournal.Begin(gtaGame.Key, "geo11", jroot);
    OdySee.Games.Pipelines.GameRunner.StoryModePrepare(gj, gctx);
    var cl = File.ReadAllText(Path.Combine(gta, "commandline.txt"));
    Check("story mode: -nobattleye added, own line kept", cl.Contains("-nobattleye") && cl.Contains("-ignoreDifferentVideoCard"), cl);
    Check("story mode: -nobattleye in args.txt (the launcher's own argument file)", File.Exists(Path.Combine(gta, "args.txt")) && File.ReadAllText(Path.Combine(gta, "args.txt")).Contains("-nobattleye"));
    gj.Restore();
    Check("story mode: args.txt removed again", !File.Exists(Path.Combine(gta, "args.txt")));
    // Geo-11 for GTA V goes in through the 3DMigoto Loader: loader in the folder, [Loader] and hook mode in d3dx.ini, all gone afterwards
    // (the generic route: with the downloaded GTA V fix the session takes that recipe instead, tested below)
    if (!OdySee.Games.Pipelines.GtaFix.Available)
    {
        string ldDir = Path.Combine(tmp, "loader", "x64"); Directory.CreateDirectory(ldDir); File.WriteAllText(Path.Combine(ldDir, "3DMigoto Loader.exe"), "loader");
        var lctx = new OdySee.Games.Pipelines.PipelineContext { Game = new OdySee.Games.Library.InstalledGame { Store = OdySee.Games.Library.GameStore.Manual, StoreId = "gta-loader", Title = "GTA", InstallDir = gta }, Mode = new OdySee.Games.Profiles.StereoMode { Type = OdySee.Games.Profiles.StereoModeType.Geo11 }, GameExe = Path.Combine(gta, "GTA5.exe"), JournalRoot = jroot,
            Tools = new() { Geo11Dir = geo }, SrRuntime = new OdySee.Displays.SrRuntimeInfo { BinDir = tmp, Vendor = "test" } };
        var lj = new OdySee.Games.Pipelines.Geo11Pipeline().Prepare(lctx);
        string ini = File.ReadAllText(Path.Combine(gta, "d3dx.ini"));
        Check("GTA V: 3DMigoto Loader placed, [Loader] target and hook mode in d3dx.ini", File.Exists(Path.Combine(gta, "3DMigoto Loader.exe")) && lctx.LoaderExe != null
            && System.Text.RegularExpressions.Regex.IsMatch(ini, @"(?m)^\s*target\s*=\s*GTA5\.exe") && System.Text.RegularExpressions.Regex.IsMatch(ini, @"(?m)^\s*hook\s*=\s*recommended skip_dxgi_factory"), ini);
        lj.Restore();
        Check("GTA V: loader and Geo-11 removed again", !File.Exists(Path.Combine(gta, "3DMigoto Loader.exe")) && !File.Exists(Path.Combine(gta, "d3dx.ini")) && !File.Exists(Path.Combine(gta, "d3d11.dll")));
    }
    // GTA V with the downloaded fix (3DJ + Acer SpatialLabs geo-11): into a fake game folder and out again
    if (OdySee.Games.Pipelines.GtaFix.Available)
    {
        string fx = Path.Combine(tmp, "gta-fix"); Directory.CreateDirectory(fx);
        var fj = OdySee.Games.Pipelines.InstallJournal.Begin("gta-fix-test", "geo11", jroot);
        string loader = OdySee.Games.Pipelines.GtaFix.Install(fj, fx, _ => { });
        string fini = File.ReadAllText(Path.Combine(fx, "d3dx.ini"));
        Check("GTA V fix: SpatialLabs d3d11.dll, SpatialLabs3D.dll, shader fixes, loader; the loader does not start the game",
            File.Exists(loader) && File.Exists(Path.Combine(fx, "SpatialLabs3D.dll")) && File.Exists(Path.Combine(fx, "ShaderFixes", "3dvision2sbs.ini"))
            && new FileInfo(Path.Combine(fx, "d3d11.dll")).Length == new FileInfo(Path.Combine(OdySee.Games.Pipelines.GtaFix.Root, "sl", "x64", "d3d11.dll")).Length
            && System.Text.RegularExpressions.Regex.IsMatch(fini, @"(?m)^[ \t]*;launch[ \t]*=") && !System.Text.RegularExpressions.Regex.IsMatch(fini, @"(?m)^[ \t]*launch[ \t]*=")
            && System.Text.RegularExpressions.Regex.IsMatch(fini, @"(?m)^[ \t]*target[ \t]*=[ \t]*GTA5\.exe"));
        fj.Restore();
        Check("GTA V fix: removed again", Directory.GetFileSystemEntries(fx).Length == 0);
        string fs2 = OdySee.Games.Pipelines.GtaFix.Settings("<a><DX_Version value=\"0\" /><TXAA_Enabled value=\"true\" /><PostFX value=\"3\" /><DoF value=\"true\" /><Stereo value=\"0\" /><Windowed value=\"2\" /><Shadow_Distance value=\"2.000000\" /></a>", -1, -1, 0, -1, -1);
        Check("GTA V fix: settings DX11, TXAA off, Post-FX High, no DoF, Stereo on, full screen, shadow distance 0",
            fs2.Contains("<DX_Version value=\"2\" />") && fs2.Contains("<TXAA_Enabled value=\"false\" />") && fs2.Contains("<PostFX value=\"1\" />") && fs2.Contains("<DoF value=\"false\" />")
            && fs2.Contains("<Stereo value=\"1\" />") && fs2.Contains("<Windowed value=\"0\" />") && fs2.Contains("<Shadow_Distance value=\"1.000000\" />"), fs2);
    }
    // wiz3D (Stereopticon): the list knows GTA V; the session puts the DX10-11 64-bit build next to the exe and takes it out again
    if (OdySee.Games.Pipelines.Wiz3d.IsDownloaded)
    {
        var wg = new OdySee.Games.Library.InstalledGame { Store = OdySee.Games.Library.GameStore.Manual, StoreId = "wiz-gta", Title = "Grand Theft Auto V Legacy", InstallDir = gta };
        var we = OdySee.Games.Pipelines.Wiz3d.Find(wg, Path.Combine(gta, "GTA5.exe"));
        Check("wiz3D: GTA V found in the compatibility list (working, DX10-11 64-bit)", we != null && we.Status == "working" && we.Install.Contains("Stereo-Injector/DX10-11/64-bit"), we?.Status);
        Check("wiz3D: unknown games are not matched", OdySee.Games.Pipelines.Wiz3d.Find(new OdySee.Games.Library.InstalledGame { Title = "No Such Game 12345" }, Path.Combine(gameDir, "NoSuchGame12345.exe")) == null);
        var wctx = new OdySee.Games.Pipelines.PipelineContext { Game = wg, Mode = new OdySee.Games.Profiles.StereoMode { Type = OdySee.Games.Profiles.StereoModeType.Wiz3D }, GameExe = Path.Combine(gta, "GTA5.exe"), JournalRoot = jroot,
            Tools = new(), SrRuntime = new OdySee.Displays.SrRuntimeInfo { BinDir = tmp, Vendor = "test" } };
        var wj = new OdySee.Games.Pipelines.Wiz3dPipeline().Prepare(wctx);
        string wcfg = File.Exists(Path.Combine(gta, "wiz3D_Config.xml")) ? File.ReadAllText(Path.Combine(gta, "wiz3D_Config.xml")) : "";
        Check("wiz3D: build, output DLLs and config next to the exe; SR weave, no statistics",
            File.Exists(Path.Combine(gta, "S3DWrapperD3D10.dll")) && File.Exists(Path.Combine(gta, "d3d11.dll")) && File.Exists(Path.Combine(gta, "OutputMethods", "SimulatedRealityWeaveOutput.dll"))
            && wcfg.Contains("<OutputMode Value=\"SRWeave\"") && wcfg.Contains("<SendStatistics Value=\"0\"") && !File.Exists(Path.Combine(gta, "Uninstall_wiz3D.bat")));
        string ws = OdySee.Games.Pipelines.GtaSettings.ForWiz3d("<a><Windowed value=\"0\" /><Stereo value=\"0\" /><DX_Version value=\"0\" /><TXAA_Enabled value=\"true\" /></a>", -1, -1, 0, -1, -1);
        Check("wiz3D GTA V settings: full screen requested (not GTA's borderless window), Stereo on, DX11, TXAA off", ws.Contains("<Windowed value=\"0\" />") && ws.Contains("<Stereo value=\"1\" />") && ws.Contains("<DX_Version value=\"2\" />") && ws.Contains("<TXAA_Enabled value=\"false\" />"), ws);
        wj.Restore();
        Check("wiz3D: removed again", !File.Exists(Path.Combine(gta, "d3d11.dll")) && !File.Exists(Path.Combine(gta, "wiz3D_Config.xml")) && !Directory.Exists(Path.Combine(gta, "OutputMethods")));
    }
    // wiz3D UserProfile.xml (its own format): read, change the active preset in place, keep everything else
    {
        string wd = Path.Combine(tmp, "wizprofile"); Directory.CreateDirectory(wd);
        File.WriteAllText(Path.Combine(wd, "UserProfile.xml"), """
            <?xml version="1.0" encoding="UTF-8" ?>
            <Profiles Version="1">
                <Profile Name="GTA V">
                    <File Name="GTA5.exe" />
                    <SwapEyes Value="0" />
                    <StereoActive Value="1" />
                    <ConvergenceShift Value="0.000000" />
                    <Presets Active="1">
                        <Preset Index="0">
                            <One_div_ZPS Value="0.100000" />
                            <StereoBase Value="0.160000" />
                            <AutoFocusEnable Value="0" />
                        </Preset>
                        <Preset Index="1">
                            <One_div_ZPS Value="0.100000" />
                            <StereoBase Value="0.160000" />
                            <AutoFocusEnable Value="0" />
                        </Preset>
                        <Preset Index="2">
                            <One_div_ZPS Value="0.100000" />
                            <StereoBase Value="0.160000" />
                            <AutoFocusEnable Value="0" />
                        </Preset>
                    </Presets>
                    <Mono><PixelShader CRC="1234ABCD" /></Mono>
                </Profile>
            </Profiles>
            
            """);
        var wp = OdySee.Games.Pipelines.Wiz3dProfile.Read(wd);
        Check("wiz3D profile: read (preset 2 active, depth 0.16, convergence 0.1)", wp.ActivePreset == 1 && Math.Abs(wp.StereoBase[1] - 0.16f) < 1e-4 && Math.Abs(wp.OneDivZps[1] - 0.1f) < 1e-4 && wp.StereoActive);
        wp.StereoBase[1] = 0.08f; wp.OneDivZps[1] = 0.25f; wp.ConvergenceShift = -0.02f; wp.SwapEyes = true;
        wp.Save(wd, "GTA V", "GTA5.exe");
        var wp2 = OdySee.Games.Pipelines.Wiz3dProfile.Read(wd); string wtx = File.ReadAllText(Path.Combine(wd, "UserProfile.xml"));
        Check("wiz3D profile: written in place, other presets and ShaderHunter entries kept",
            Math.Abs(wp2.StereoBase[1] - 0.08f) < 1e-4 && Math.Abs(wp2.OneDivZps[1] - 0.25f) < 1e-4 && Math.Abs(wp2.ConvergenceShift + 0.02f) < 1e-4 && wp2.SwapEyes
            && Math.Abs(wp2.StereoBase[0] - 0.16f) < 1e-4 && wtx.Contains("<PixelShader CRC=\"1234ABCD\" />"), wtx);
        File.Delete(Path.Combine(wd, "UserProfile.xml"));
        new OdySee.Games.Pipelines.Wiz3dProfile { ActivePreset = 2 }.Save(wd, "GTA V", "GTA5.exe");
        var wp3 = OdySee.Games.Pipelines.Wiz3dProfile.Read(wd);
        Check("wiz3D profile: a new one for the game when there is none", wp3.ActivePreset == 2 && File.ReadAllText(Path.Combine(wd, "UserProfile.xml")).Contains("<File Name=\"GTA5.exe\" />"));
    }
    {
        // Minecraft + StereoCraft: the mode becomes SBS_HALF, other settings stay; command lines can be read (the OdySee 3D profile check)
        string mc = Path.Combine(Path.GetTempPath(), "odysee-mc-test", "stereoscopic-options.json");
        Directory.CreateDirectory(Path.GetDirectoryName(mc));
        File.WriteAllText(mc, "{\n  \"mode\": \"OFF\",\n  \"ipd\": 0.07,\n  \"swapEyes\": true\n}\n");
        OdySee.Games.Pipelines.MinecraftStereo.EnsureSbsHalf(null, mc);
        string mcText = File.ReadAllText(mc);
        Check("Minecraft: StereoCraft mode set to SBS_HALF, IPD and eye swap kept", mcText.Contains("\"mode\": \"SBS_HALF\"") && mcText.Contains("\"ipd\": 0.07") && mcText.Contains("\"swapEyes\": true"), mcText);
        File.Delete(mc);
        OdySee.Games.Pipelines.MinecraftStereo.EnsureSbsHalf(null, mc);
        Check("Minecraft: a missing StereoCraft config is created with SBS_HALF", File.ReadAllText(mc).Contains("\"mode\": \"SBS_HALF\""));
        string mcCl = OdySee.Games.Pipelines.MinecraftStereo.CommandLine(Environment.ProcessId);
        Check("Minecraft: a process's command line can be read (to tell the OdySee 3D profile from the normal one)", mcCl != null && mcCl.Contains("OdySee.SelfTest", StringComparison.OrdinalIgnoreCase), mcCl ?? "null");
    }
    {
        // source ports: OpenCiM (ReGS) shows up when it is installed, with regs.exe, its own name as text (no Cities in Motion art)
        var ports = new OdySee.Games.Library.SourcePortScanner().Scan().ToList();
        bool cimInstalled = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "OpenCiM", "regs.exe"));
        var cim = ports.FirstOrDefault(g => g.StoreId == "opencim");
        Check("source ports: OpenCiM found when installed (regs.exe, no borrowed art, own description)", cimInstalled ? cim != null && cim.LaunchExe.EndsWith("regs.exe", StringComparison.OrdinalIgnoreCase) && cim.ArtSteamId == null && cim.Description != null : cim == null,
            cim == null ? "not found" : cim.LaunchExe);
        // OpenCiM weaves with Leia SR itself: the advisor picks "built in", never a wrapper
        if (cim != null)
        {
            var sup = OdySee.Games.Compatibility.LayerAdvisor.Advise(cim, null, cim.LaunchExe);
            Check("OpenCiM: built-in 3D, no wrapper", sup.Layer == OdySee.Games.Compatibility.SupportLayer.BuiltIn && !sup.Alternatives.Contains(OdySee.Games.Compatibility.SupportLayer.Vk3d), sup.Layer.ToString());
        }
        string cimSet = Path.Combine(Path.GetTempPath(), "odysee-cim-settings.script");
        File.WriteAllText(cimSet, "$regsTaa = 1;\n$regsStereo = 12;\n$regsStereoDepth = 70;\n");
        int? cimMode = OdySee.Games.Pipelines.BuiltInStereo.OpenCimStereoMode(cimSet);
        File.WriteAllText(cimSet, "$regsTaa = 1;\n");
        Check("OpenCiM: stereo setting read ($regsStereo, missing = unknown)", cimMode == 12 && OdySee.Games.Pipelines.BuiltInStereo.OpenCimStereoMode(cimSet) == null, cimMode?.ToString());
        File.Delete(cimSet);
    }
    {
        // setup guides (docs/guides/*.md): every guide parses into steps, finds its games, and names only known checks and buttons
        string gdir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "docs", "guides");
        var guides = Directory.GetFiles(gdir, "*.md").Select(f => OdySee.Games.Guides.SetupGuide.Parse(Path.GetFileNameWithoutExtension(f), File.ReadAllText(f))).ToList();
        Check("guides: all parse with steps", guides.Count >= 3 && guides.All(g => g.Steps.Count >= 2 && g.Title != g.Id && g.Intro.Count > 0), string.Join(", ", guides.Select(g => g.Id + ":" + g.Steps.Count)));
        var knownChecks = new[] { "odyssey.usb", "wiz3d.downloaded", "wiz3d.gtafix", "minecraft.fabric", "minecraft.mods", "minecraft.profile", "minecraft.sbs", "opencim.stereo" };
        var knownActions = new[] { "wiz3d.download", "wiz3d.gtafix", "play", "minecraft.mods", "minecraft.profile", "minecraft.sbs", "folder:minecraft.mods" };
        var badIds = guides.SelectMany(g => g.Steps).SelectMany(s => (s.Check == null ? new string[0] : new[] { s.Check }).Where(c => !knownChecks.Contains(c))
            .Concat(s.Actions.Select(a => a.id).Where(a => !knownActions.Contains(a) && !a.StartsWith("url:https://")))).ToList();
        Check("guides: only known checks and buttons", badIds.Count == 0, string.Join(", ", badIds));
        Check("guides: checks answer", knownChecks.All(c => OdySee.Games.Guides.GuideChecks.Run(c).Detail is { Length: > 0 }), "");
        OdySee.Games.Guides.SetupGuide For(OdySee.Games.Library.InstalledGame g, string exe) => guides.FirstOrDefault(x => x.Matches(g, exe));
        var gtaG = new OdySee.Games.Library.InstalledGame { Store = OdySee.Games.Library.GameStore.Steam, StoreId = "271590", Title = "Grand Theft Auto V Legacy" };
        var mc = new OdySee.Games.Library.InstalledGame { Store = OdySee.Games.Library.GameStore.Xbox, StoreId = "Microsoft.4297127D64EC6_8wekyb3d8bbwe!Minecraft", Title = "Minecraft Launcher" };
        var cimG = new OdySee.Games.Library.InstalledGame { Store = OdySee.Games.Library.GameStore.Manual, StoreId = "opencim", Title = "OpenCiM" };
        var other = new OdySee.Games.Library.InstalledGame { Store = OdySee.Games.Library.GameStore.Steam, StoreId = "620", Title = "Portal 2" };
        var javaOther = new OdySee.Games.Library.InstalledGame { Store = OdySee.Games.Library.GameStore.Manual, Title = "Some Java game" };
        Check("guides: the right guide per game", For(gtaG, @"C:\g\GTA5.exe")?.Id == "gta-v" && For(mc, @"C:\j\javaw.exe")?.Id == "minecraft-java" && For(cimG, @"C:\o\regs.exe")?.Id == "opencim"
            && For(other, @"C:\p\portal2.exe") == null && For(javaOther, @"C:\j\javaw.exe") == null, "");
        var md = OdySee.Games.Guides.SetupGuide.Parse("t", "---\ntitle: T\nmatch: exe:a.exe\n---\nIntro **bold** [link](http://x).\n\n## One\nDo `this`.\n<!-- check: odyssey.usb -->\n<!-- action: url:https://a | Open -->\n- item\n");
        Check("guides: markdown read (marks out, check, button, list)", md.Intro[0] == "Intro bold link." && md.Steps[0].Text[0] == "Do this." && md.Steps[0].Check == "odyssey.usb"
            && md.Steps[0].Actions[0] == ("url:https://a", "Open") && md.Steps[0].Text[1] == "• item", string.Join(" | ", md.Steps[0].Text));
    }
    Check("story mode: commandline.txt restored", File.ReadAllText(Path.Combine(gta, "commandline.txt")) == "  -ignoreDifferentVideoCard\r\n");

    string rs = Path.Combine(tmp, "reshade"); Directory.CreateDirectory(rs); File.WriteAllText(Path.Combine(rs, "ReShade64.dll"), "RESHADE");
    string sh = Path.Combine(tmp, "shaders"); Directory.CreateDirectory(sh); File.WriteAllText(Path.Combine(sh, "Rendepth.fx"), "fx");
    ctx.Mode = new OdySee.Games.Profiles.StereoMode { Type = OdySee.Games.Profiles.StereoModeType.ReshadeDepth, Shader = "Rendepth.fx", Preset = new() { ["Depth_Strength"] = "1.2" } };
    ctx.Tools = new() { ReShadeDir = rs, ReShadeShaderDir = sh };
    var rsP = new OdySee.Games.Pipelines.ReShadePipeline();
    var issues = rsP.Check(ctx);
    Check("reshade check: only the missing-weaver warning", issues.Count == 1 && issues[0].Contains("fine for testing"), string.Join("; ", issues));
    var j2 = rsP.Prepare(ctx);
    Check("reshade as dxgi.dll + preset", File.ReadAllText(Path.Combine(gameDir, "dxgi.dll")) == "RESHADE"
        && File.ReadAllText(Path.Combine(gameDir, "OdySee-ReShadePreset.ini")).Contains("Techniques=Rendepth@Rendepth.fx")
        && File.ReadAllText(Path.Combine(gameDir, "ReShade.ini")).Contains("PresetPath = .\\OdySee-ReShadePreset.ini"));
    Check("reshade restore clean", j2.Restore().Count == 0 && Directory.GetFileSystemEntries(gameDir).Length == 2);
}

Console.WriteLine("Games: profile JSON round-trip");
{
    var p = new OdySee.Games.Profiles.GameProfile { Id = "portal-2", Title = "Portal 2", Match = new() { SteamAppId = 620 },
        Modes = { new() { Type = OdySee.Games.Profiles.StereoModeType.ReshadeDepth, Shader = "Rendepth.fx" } } };
    string dir = Path.Combine(tmp, "profiles"); OdySee.Games.Profiles.ProfileDatabase.Save(p, dir);
    string json = File.ReadAllText(Path.Combine(dir, "portal-2.json"));
    var db = OdySee.Games.Profiles.ProfileDatabase.Load(dir);
    Check("kebab enum in json", json.Contains("\"reshade-depth\""), json);
    Check("loads + matches steam id", db.Errors.Count == 0 && db.Find(new() { Store = OdySee.Games.Library.GameStore.Steam, StoreId = "620", InstallDir = tmp })?.Id == "portal-2");
}
Console.WriteLine("SR tuning files (fake runtime)");
{
    string top = Path.Combine(tmp, "LeiaSR");
    string pl = Path.Combine(top, "Platform", "products", "ET"); string tr = Path.Combine(top, "Tracker", "products", "ET");
    Directory.CreateDirectory(pl); Directory.CreateDirectory(tr);
    File.WriteAllText(Path.Combine(pl, "player.ini"), "xfactor_dc=0.0128535\r\nxfactor_a=0.05\r\n");
    File.WriteAllText(Path.Combine(tr, "ft_user.ini"), "[OpenFaceParameters]\r\nx=1\r\n[ApplicationParameters]\r\ncameraLatency_s = 0.0207 ; latency\r\npredictionTime_s = 0.0156 ; estimated latency\r\nmaxPosFrequency=240\r\n[Recorder]\r\nrecordFrames = false\r\n");
    var f = OdySee.Games.Tuning.SrTuning.Locate("ET", top);
    Check("locate both files", f.PlayerExists && f.TrackerExists);
    var r = OdySee.Games.Tuning.SrTuning.Read(f);
    Check("read values", r.XfactorDc == 0.0128535 && r.XfactorA == 0.05 && r.PredictionTimeS == 0.0156 && r.MaxPosFrequency == 240 && r.CameraLatencyS == 0.0207, r.ToString());
    // write without the service restart / backup side effects: use the same text transforms ApplyDirect uses
    string p2 = OdySee.Games.Tuning.SrTuning.WriteFlat(File.ReadAllText(Path.Combine(pl, "player.ini")), new() { ["xfactor_a"] = "0", ["show_left_view_when_not_tracking"] = "no" });
    Check("player.ini write", p2.Contains("xfactor_a=0") && p2.Contains("xfactor_dc=0.0128535") && p2.Contains("show_left_view_when_not_tracking=no"));
    string t2 = OdySee.Games.Pipelines.IniEditor.Apply(File.ReadAllText(Path.Combine(tr, "ft_user.ini")), new() { ["ApplicationParameters"] = new() { ["predictionTime_s"] = "0.008" } });
    Check("ft_user.ini write keeps comment + section", t2.Contains("predictionTime_s = 0.008 ; estimated latency") && t2.IndexOf("predictionTime_s") < t2.IndexOf("[Recorder]") && t2.Contains("recordFrames = false"));
    Check("165 Hz preset", OdySee.Games.Tuning.SrTuningValues.SuggestedPrediction(165) == 0.008 && OdySee.Games.Tuning.SrTuningValues.SuggestedPrediction(60) == 0.0156);
}
Console.WriteLine("Hand pointer: gesture engine (simulated hands)");
{
    var s = new OdySee.Hands.GestureSettings();
    var eng = new OdySee.Hands.GestureEngine(s, 0, 0, 1920, 1080);
    double t = 0; var all = new List<OdySee.Hands.GestureEvent>();
    OdySee.Hands.GestureFrame Step(float u, float v, float pinch = 0, bool visible = true)
    {
        t += 1.0 / 60;
        var hands = visible ? new[] { OdySee.Hands.SimulatedHand.Create(u, v, pinch: pinch, time: t) } : Array.Empty<OdySee.Hands.HandLandmarks>();
        var fr = eng.Process(hands, t); all.AddRange(fr.Events); return fr;
    }
    // arming: no cursor control in the first 0.25 s
    for (int i = 0; i < 10; i++) Step(0.5f, 0.45f);
    Check("arming: no events before activate delay", all.Count == 0 && eng.State == OdySee.Hands.PointerState.Arming);
    for (int i = 0; i < 30; i++) Step(0.5f, 0.45f);
    Check("pointing after delay", eng.State == OdySee.Hands.PointerState.Pointing);
    Check("SendInput INPUT size matches native", OdySee.Hands.SendInputCursor.InputSize == (IntPtr.Size == 8 ? 40 : 28), OdySee.Hands.SendInputCursor.InputSize.ToString());
    var aim = OdySee.Hands.GestureEngine.AimPoint(OdySee.Hands.SimulatedHand.Create(0.5f, 0.45f));
    // hand moves to image-RIGHT → cursor moves LEFT (mirror)
    double x0 = eng.Process(new[] { OdySee.Hands.SimulatedHand.Create(0.5f, 0.45f) }, t += 0.016).CursorX;
    for (int i = 0; i < 40; i++) Step(0.6f, 0.45f);
    double x1 = eng.Process(new[] { OdySee.Hands.SimulatedHand.Create(0.6f, 0.45f) }, t += 0.016).CursorX;
    Check("mirror: hand right in image → cursor left", x1 < x0 - 200, $"{x0:0} → {x1:0}");
    // hysteresis: ratio between on/off does not toggle
    float r30 = OdySee.Hands.GestureEngine.PinchRatio(OdySee.Hands.SimulatedHand.Create(0.6f, 0.45f, pinch: 0.70f));
    all.Clear(); for (int i = 0; i < 20; i++) Step(0.6f, 0.45f, 0.70f);
    Check("hysteresis band: no down", !all.Exists(e => e.Kind == OdySee.Hands.GestureEventKind.Down), "ratio " + r30.ToString("0.00"));
    // quick tap = click at the aimed position
    all.Clear(); for (int i = 0; i < 20; i++) Step(0.6f, 0.45f);
    double aimX = eng.Process(new[] { OdySee.Hands.SimulatedHand.Create(0.6f, 0.45f) }, t += 0.016).CursorX;
    for (int i = 0; i < 5; i++) Step(0.6f, 0.45f, 1f);  // pinch ~83 ms
    for (int i = 0; i < 3; i++) Step(0.6f, 0.45f, 0f);
    var down = all.Find(e => e.Kind == OdySee.Hands.GestureEventKind.Down); var up = all.Find(e => e.Kind == OdySee.Hands.GestureEventKind.Up);
    Check("tap → down + up", all.Exists(e => e.Kind == OdySee.Hands.GestureEventKind.Down) && all.Exists(e => e.Kind == OdySee.Hands.GestureEventKind.Up));
    Check("tap clicks where aimed", Math.Abs(down.X - aimX) < 3 && Math.Abs(up.X - down.X) < 0.5 && Math.Abs(up.Y - down.Y) < 0.5, $"aim {aimX:0} down {down.X:0} up {up.X:0}");
    // pinch-hold + move = drag (moves between down and up)
    all.Clear();
    for (int i = 0; i < 15; i++) Step(0.6f, 0.45f, 1f);
    for (int i = 0; i < 30; i++) Step(0.6f - i * 0.004f, 0.45f, 1f);
    for (int i = 0; i < 3; i++) Step(0.48f, 0.45f, 0f);
    int iDown = all.FindIndex(e => e.Kind == OdySee.Hands.GestureEventKind.Down), iUp = all.FindIndex(e => e.Kind == OdySee.Hands.GestureEventKind.Up);
    Check("drag: moves between down and up", iDown >= 0 && iUp > iDown && all.Skip(iDown + 1).Take(iUp - iDown - 1).Count(e => e.Kind == OdySee.Hands.GestureEventKind.Move) > 10);
    // hand lost while pinching → button released after LoseDelay
    all.Clear();
    for (int i = 0; i < 15; i++) Step(0.5f, 0.45f, 1f);
    for (int i = 0; i < 30; i++) Step(0, 0, visible: false);
    Check("lost hand releases button", all.Exists(e => e.Kind == OdySee.Hands.GestureEventKind.Up) && eng.State == OdySee.Hands.PointerState.NoHand);
    // 1€ filter reduces jitter
    var rnd = new Random(1); var f1 = new OdySee.Hands.OneEuroFilter(1.2, 0.015); double sq = 0, sqIn = 0;
    for (int i = 0; i < 600; i++) { double n = (rnd.NextDouble() - 0.5) * 20; double o = f1.Filter(1000 + n, i / 60.0); if (i > 60) { sq += (o - 1000) * (o - 1000); sqIn += n * n; } }
    Check("1€ filter cuts jitter > 50 %", Math.Sqrt(sq) < 0.5 * Math.Sqrt(sqIn), $"in {Math.Sqrt(sqIn / 540):0.00} out {Math.Sqrt(sq / 540):0.00} px rms");
}
Console.WriteLine("SR eye-tracker shared frames");
unsafe
{
    string name = @"Local\OdySeeTestTrackerCam_" + Environment.ProcessId;
    using var mmf = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(name, 1 << 20);
    using var mtx = new Mutex(false, name + "Mutex");
    using var acc = mmf.CreateViewAccessor();
    byte* p = null; acc.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
    byte[] Grey(int w, int h, int seed) { var b = new byte[w * h]; for (int i = 0; i < b.Length; i++) b[i] = (byte)((i * 7 + seed) & 0xFF); return b; }
    var left = Grey(64, 48, 0); var right = Grey(64, 48, 100);
    OdySee.Camera.SrTrackerCamera.Encode(p, 1 << 20, 41, 1000, (48, 64, 1, left), (48, 64, 1, right));
    var dec = OdySee.Camera.SrTrackerCamera.Decode(p, 1 << 20, out ulong fid);
    Check("decode stereo pair side by side", dec != null && dec.Width == 128 && dec.Height == 48 && fid == 41, dec == null ? "null" : $"{dec.Width}x{dec.Height} id {fid}");
    Check("grey → BGRA, right eye at x=64", dec != null && dec.Bgra[(5 * 128 + 3) * 4] == left[5 * 64 + 3] && dec.Bgra[(5 * 128 + 64 + 3) * 4 + 2] == right[5 * 64 + 3] && dec.Bgra[3] == 255);
    var got = new System.Collections.Concurrent.BlockingCollection<OdySee.Camera.CameraFrame>();
    using (var cam = OdySee.Camera.SrTrackerCamera.Open(name))
    {
        cam.FrameArrived += f => got.Add(f);
        Check("reader opens the section + sees size", cam.Width == 128 && cam.Height == 48, $"{cam.Width}x{cam.Height}");
        bool none = !got.TryTake(out _, 150); // same frame id → nothing new
        mtx.WaitOne(); OdySee.Camera.SrTrackerCamera.Encode(p, 1 << 20, 42, 1016, (48, 64, 3, Grey(64 * 3, 48, 5).Take(64 * 48 * 3).ToArray())); mtx.ReleaseMutex();
        bool next = got.TryTake(out var f2, 1000);
        Check("only new frame ids are delivered", none && next && f2!.Width == 64, next ? $"{f2!.Width}x{f2.Height}" : "timeout");
        mtx.WaitOne();
        bool blocked = !got.TryTake(out _, 120); // writer holds the mutex → reader waits
        OdySee.Camera.SrTrackerCamera.Encode(p, 1 << 20, 43, 1032, (48, 64, 1, left)); mtx.ReleaseMutex();
        Check("reader respects the writer mutex", blocked && got.TryTake(out _, 1000));
    }
    acc.SafeMemoryMappedViewHandle.ReleasePointer();
    Check("missing section reported", !OdySee.Camera.SrTrackerCamera.IsAvailable(out var why, @"Local\OdySeeNoSuchSection") && why != null);
}

Console.WriteLine("Hand gestures");
{
    var poses = new[] { OdySee.Hands.HandPose.Open, OdySee.Hands.HandPose.Fist, OdySee.Hands.HandPose.Point, OdySee.Hands.HandPose.Victory, OdySee.Hands.HandPose.ThumbsUp, OdySee.Hands.HandPose.ThumbsDown, OdySee.Hands.HandPose.Pinch };
    var wrong = poses.Where(p => OdySee.Hands.HandPoseClassifier.Classify(OdySee.Hands.SimulatedHand.CreatePose(0.5f, 0.5f, p)) != p).ToList();
    Check("pose classifier: open, fist, point, victory, thumbs up/down, pinch", wrong.Count == 0, "wrong: " + string.Join(",", wrong.Select(p => p + "→" + OdySee.Hands.HandPoseClassifier.Classify(OdySee.Hands.SimulatedHand.CreatePose(0.5f, 0.5f, p)))));
    Check("pose classifier is scale-free (far, small hand)", OdySee.Hands.HandPoseClassifier.Classify(OdySee.Hands.SimulatedHand.CreatePose(0.5f, 0.5f, OdySee.Hands.HandPose.Victory, 0.05f)) == OdySee.Hands.HandPose.Victory);

    List<OdySee.Hands.RecognizedGesture> Run(OdySee.Hands.GestureRecognizer r, double t0, int frames, Func<int, OdySee.Hands.HandLandmarks[]> hands)
    { var all = new List<OdySee.Hands.RecognizedGesture>(); for (int i = 0; i < frames; i++) all.AddRange(r.Process(hands(i), t0 + i / 60.0)); return all; }
    OdySee.Hands.HandLandmarks P(float u, float v, OdySee.Hands.HandPose p) => OdySee.Hands.SimulatedHand.CreatePose(u, v, p);

    var rec = new OdySee.Hands.GestureRecognizer();
    // image x increases → with the mirror on that is the user's left
    var g = Run(rec, 0, 15, i => new[] { P(0.35f + i * 0.02f, 0.45f, OdySee.Hands.HandPose.Open) });
    Check("swipe: fast open palm → one SwipeLeft (mirrored)", g.Count(x => x.Kind == OdySee.Hands.GestureKind.SwipeLeft) == 1 && g.Count == 1, string.Join(",", g));
    rec = new OdySee.Hands.GestureRecognizer(); rec.Settings.Mirror = false;
    g = Run(rec, 0, 15, i => new[] { P(0.35f + i * 0.02f, 0.45f, OdySee.Hands.HandPose.Open) });
    Check("swipe: same motion without mirror → SwipeRight", g.Count == 1 && g[0].Kind == OdySee.Hands.GestureKind.SwipeRight, string.Join(",", g));
    rec = new OdySee.Hands.GestureRecognizer();
    g = Run(rec, 0, 15, i => new[] { P(0.5f, 0.7f - i * 0.02f, OdySee.Hands.HandPose.Open) });
    Check("swipe up", g.Count == 1 && g[0].Kind == OdySee.Hands.GestureKind.SwipeUp, string.Join(",", g));
    rec = new OdySee.Hands.GestureRecognizer();
    g = Run(rec, 0, 120, i => new[] { P(0.4f + i * 0.0015f, 0.45f, OdySee.Hands.HandPose.Open) });
    Check("slow drift is not a swipe", !g.Any(x => x.Kind.ToString().StartsWith("Swipe")), string.Join(",", g));
    rec = new OdySee.Hands.GestureRecognizer();
    g = Run(rec, 0, 150, i => new[] { P(0.5f, 0.45f, OdySee.Hands.HandPose.Open) });
    Check("open palm held 2.5 s → PalmHold exactly once", g.Count(x => x.Kind == OdySee.Hands.GestureKind.PalmHold) == 1 && g.Count == 1, string.Join(",", g));
    g = Run(rec, 3, 30, i => new[] { P(0.5f, 0.45f, OdySee.Hands.HandPose.Fist) }).Concat(Run(rec, 3.5, 60, i => new[] { P(0.5f, 0.45f, OdySee.Hands.HandPose.Victory) })).ToList();
    Check("re-arms on a new pose: victory hold fires (fist too short)", g.Count == 1 && g[0].Kind == OdySee.Hands.GestureKind.VictoryHold, string.Join(",", g));

    rec = new OdySee.Hands.GestureRecognizer();
    g = Run(rec, 0, 60, i => new[] { P(0.45f - i * 0.003f, 0.5f, OdySee.Hands.HandPose.Pinch), P(0.55f + i * 0.003f, 0.5f, OdySee.Hands.HandPose.Pinch) });
    bool active = rec.TwoHandActive;
    var g2 = Run(rec, 1, 60, i => new[] { P(0.27f + i * 0.003f, 0.5f, OdySee.Hands.HandPose.Pinch), P(0.73f - i * 0.003f, 0.5f, OdySee.Hands.HandPose.Pinch) });
    Check("two hands pinch + pull apart → repeated ZoomIn; pointer suppressed", g.Count(x => x.Kind == OdySee.Hands.GestureKind.TwoHandZoomIn) >= 3 && !g.Any(x => x.Kind == OdySee.Hands.GestureKind.TwoHandZoomOut) && active, string.Join(",", g));
    Check("two hands pinch + push together → ZoomOut", g2.Count(x => x.Kind == OdySee.Hands.GestureKind.TwoHandZoomOut) >= 3 && !g2.Any(x => x.Kind == OdySee.Hands.GestureKind.TwoHandZoomIn), string.Join(",", g2));
    rec = new OdySee.Hands.GestureRecognizer();
    g = Run(rec, 0, 60, i => { double a = i * Math.PI / 180 * 1.2; float r = 0.15f; return new[] { P(0.5f - r * (float)Math.Cos(a), 0.5f - r * (float)Math.Sin(a), OdySee.Hands.HandPose.Pinch), P(0.5f + r * (float)Math.Cos(a), 0.5f + r * (float)Math.Sin(a), OdySee.Hands.HandPose.Pinch) }; });
    Check("two hands pinch + twist → rotate steps (no zoom)", g.Count(x => x.Kind == OdySee.Hands.GestureKind.TwoHandRotateCcw || x.Kind == OdySee.Hands.GestureKind.TwoHandRotateCw) >= 2 && !g.Any(x => x.Kind.ToString().Contains("Zoom")), string.Join(",", g));
    rec = new OdySee.Hands.GestureRecognizer();
    g = Run(rec, 0, 90, i => new[] { P(0.3f, 0.5f, OdySee.Hands.HandPose.Open), P(0.7f, 0.5f, OdySee.Hands.HandPose.Open) });
    var g3 = Run(rec, 2, 90, i => new[] { P(0.3f, 0.5f, OdySee.Hands.HandPose.Fist), P(0.7f, 0.5f, OdySee.Hands.HandPose.Fist) });
    Check("both palms held → BothPalmsHold once; both fists → BothFistsHold", g.Count == 1 && g[0].Kind == OdySee.Hands.GestureKind.BothPalmsHold && g3.Count == 1 && g3[0].Kind == OdySee.Hands.GestureKind.BothFistsHold, string.Join(",", g.Concat(g3)));

    var b = OdySee.Hands.GestureBindings.FromNames(new OdySee.Hands.GestureBindings { [OdySee.Hands.GestureKind.ThumbsUpHold] = OdySee.Hands.GestureAction.Space }.ToNames());
    Check("bindings round-trip through names", b[OdySee.Hands.GestureKind.ThumbsUpHold] == OdySee.Hands.GestureAction.Space && b[OdySee.Hands.GestureKind.PalmHold] == OdySee.Hands.GestureAction.PlayPause);
    var ex = new OdySee.Hands.GestureActionExecutor { DryRun = true }; var app = new List<OdySee.Hands.GestureAction>(); ex.AppAction += a => app.Add(a);
    foreach (var a in new[] { OdySee.Hands.GestureAction.ZoomIn, OdySee.Hands.GestureAction.ShowDesktop, OdySee.Hands.GestureAction.PlayPause, OdySee.Hands.GestureAction.Toggle3D }) ex.Execute(a);
    Check("actions: ctrl+wheel, Win+D, media key, app callback", ex.Recorded.SequenceEqual(new[] { "ctrl+wheel:120", "keys:0x5B+0x44", "keys:0xB3", "app:Toggle3D" }) && app.SequenceEqual(new[] { OdySee.Hands.GestureAction.Toggle3D }), string.Join(" | ", ex.Recorded));
}
Console.WriteLine("Gesture profiles, key combos, air writing");
{
    Check("key combo Ctrl+Shift+S", OdySee.Hands.KeyCombo.Parse("Ctrl+Shift+S").SequenceEqual(new ushort[] { 0x11, 0x10, 0x53 }));
    Check("key combo Alt+F4 / Win+Tab / MediaPlay", OdySee.Hands.KeyCombo.Parse("Alt+F4").SequenceEqual(new ushort[] { 0x12, 0x73 }) && OdySee.Hands.KeyCombo.Parse("win + tab").SequenceEqual(new ushort[] { 0x5B, 0x09 }) && OdySee.Hands.KeyCombo.Parse("MediaPlay").SequenceEqual(new ushort[] { 0xB3 }));
    Check("invalid key combo rejected", OdySee.Hands.KeyCombo.Parse("Ctrl+Foo").Length == 0 && !OdySee.Hands.KeyCombo.IsValid(""));
    var bb = new OdySee.Hands.GestureBindings(); bb.Set(OdySee.Hands.GestureKind.ThumbsUpHold, OdySee.Hands.GestureAction.KeyCombo, "Ctrl+T");
    var rt = OdySee.Hands.GestureBindings.FromNames(bb.ToNames());
    Check("binding with key-combo argument round-trips", rt[OdySee.Hands.GestureKind.ThumbsUpHold] == OdySee.Hands.GestureAction.KeyCombo && rt.Argument(OdySee.Hands.GestureKind.ThumbsUpHold) == "Ctrl+T");
    var ex2 = new OdySee.Hands.GestureActionExecutor { DryRun = true };
    ex2.Execute(OdySee.Hands.GestureAction.KeyCombo, "Ctrl+Shift+S"); ex2.Execute(OdySee.Hands.GestureAction.TypeText, "hallo");
    Check("executor: key combo and text", ex2.Recorded.SequenceEqual(new[] { "keys:0x11+0x10+0x53", "text:hallo" }), string.Join(" | ", ex2.Recorded));
    var profs = OdySee.Hands.GestureProfile.Starter();
    Check("profile per foreground app (chrome → browser, vlc → video, other → default)",
        OdySee.Hands.GestureProfile.Select(profs, "chrome").Name == "Web browser" && OdySee.Hands.GestureProfile.Select(profs, "VLC").Name == "Video players" && OdySee.Hands.GestureProfile.Select(profs, "notepad").Name == "Default");

    // air writing: "HI" written with the index finger (Point pose = pen down, open hand = pen up)
    var aw = new OdySee.Hands.AirWriter { Mirror = false };
    List<List<OdySee.Hands.InkPoint>> word = null; aw.WordCompleted += w => word = w;
    double t = 0;
    void Stroke(float x1, float y1, float x2, float y2)
    {
        for (int i = 0; i <= 20; i++)
        {
            float x = x1 + (x2 - x1) * i / 20f, y = y1 + (y2 - y1) * i / 20f;
            // place the hand so the index fingertip lands on (x, y): open index tip is at (-0.04, -0.10) relative to (u, v)
            var h = OdySee.Hands.SimulatedHand.CreatePose(x + 0.04f, y + 0.10f, OdySee.Hands.HandPose.Point);
            aw.Process(h, OdySee.Hands.HandPose.Point, t); t += 1 / 60.0;
        }
        for (int i = 0; i < 6; i++) { aw.Process(OdySee.Hands.SimulatedHand.CreatePose(0.5f, 0.5f, OdySee.Hands.HandPose.Open), OdySee.Hands.HandPose.Open, t); t += 1 / 60.0; }
    }
    Stroke(0.30f, 0.30f, 0.30f, 0.50f); Stroke(0.42f, 0.30f, 0.42f, 0.50f); Stroke(0.30f, 0.40f, 0.42f, 0.40f); Stroke(0.52f, 0.30f, 0.52f, 0.50f);
    for (int i = 0; i < 90; i++) { aw.Process(null, OdySee.Hands.HandPose.Unknown, t); t += 1 / 60.0; }
    Check("air writing: 4 strokes form one word after the pause", word != null && word.Count == 4, word == null ? "no word" : word.Count + " strokes");
    var ink = new OdySee.Hands.WindowsInkRecognizer();
    if (ink.IsAvailable && word != null)
    {
        var alts = ink.Recognize(word);
        Check("Windows handwriting recognises the air-written \"HI\"", alts.Any(a => a.Equals("HI", StringComparison.OrdinalIgnoreCase)), string.Join(" | ", alts));
    }
    else Console.WriteLine("  SKIP handwriting recognizer not available: " + ink.Status);
}

Console.WriteLine("AR glasses");
{
    Check("CRC-32 (zlib) check value", OdySee.Glasses.XrealAir.Crc32(System.Text.Encoding.ASCII.GetBytes("123456789"), 0, 9) == 0xCBF43926);
    var pk = OdySee.Glasses.XrealAir.BuildImuPacket(0x19, new byte[] { 1 });
    Check("XREAL IMU start packet: 0xAA, len 4, cmd 0x19, data 1, CRC over len..data", pk[0] == 0xAA && pk[5] == 4 && pk[6] == 0 && pk[7] == 0x19 && pk[8] == 1 && BitConverter.ToUInt32(pk, 1) == OdySee.Glasses.XrealAir.Crc32(pk, 5, 4));
    var mk = OdySee.Glasses.XrealAir.BuildMcuPacket(0x08, new byte[] { 3 });
    Check("XREAL MCU display-mode packet: 0xFD, len 18, req 0x1337, cmd 0x08, data @22", mk[0] == 0xFD && mk[5] == 18 && BitConverter.ToUInt32(mk, 7) == 0x1337 && mk[15] == 8 && mk[16] == 0 && mk[22] == 3 && BitConverter.ToUInt32(mk, 1) == OdySee.Glasses.XrealAir.Crc32(mk, 5, 18));
    var rep = new byte[64]; rep[0] = 1; rep[1] = 2;
    BitConverter.GetBytes((ushort)1).CopyTo(rep, 12); BitConverter.GetBytes(1u).CopyTo(rep, 14);   // gyro mul/div
    void I24(int o, int v) { rep[o] = (byte)v; rep[o + 1] = (byte)(v >> 8); rep[o + 2] = (byte)(v >> 16); }
    I24(18, 90); I24(21, 0); I24(24, -45);                                                           // gyro deg/s: x=90, y=0, z=-45
    BitConverter.GetBytes((ushort)1).CopyTo(rep, 27); BitConverter.GetBytes(1u).CopyTo(rep, 29);
    I24(33, 0); I24(36, 0); I24(39, 1);                                                              // accel: 1 g on the device's z
    bool okp = OdySee.Glasses.XrealAir.ParseImu(rep, 0, out var gy, out var ac, out _);
    Check("XREAL IMU parse: i24 sign, deg→rad, RUB axis mapping", okp && Math.Abs(gy.X + Math.PI / 2) < 1e-4 && Math.Abs(gy.Y + Math.PI / 4) < 1e-4 && Math.Abs(gy.Z) < 1e-6 && Math.Abs(ac.Y - 9.81) < 1e-3, $"{gy} {ac}");
    var hp = OdySee.Glasses.Hid.ParsePath(@"\\?\hid#vid_3318&pid_0424&mi_03#7&2c1&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");
    Check("HID path parse (vid, pid, interface)", hp != null && hp.Vid == 0x3318 && hp.Pid == 0x0424 && hp.Interface == 3);

    var fu = new OdySee.Glasses.OrientationFusion();
    double tt = 0; var g0 = System.Numerics.Vector3.Zero; var up = new System.Numerics.Vector3(0, 9.81f, 0);
    for (int i = 0; i < 120; i++) { fu.Update(g0 + new System.Numerics.Vector3(0.01f, 0, 0), up, tt); tt += 0.01; }  // 1.2 s still (with a small gyro bias)
    for (int i = 0; i < 50; i++) { fu.Update(new System.Numerics.Vector3(0.01f, 1f, 0), up, tt); tt += 0.01; }       // 0.5 s turning left at 1 rad/s
    var (yaw, pitch, _) = new OdySee.Glasses.HeadPose(fu.Orientation, true, default, false, 0).Euler();
    Check("orientation fusion: bias removed, 0.5 s × 1 rad/s ≈ 28.6° yaw, pitch stays 0", fu.Calibrated && Math.Abs(yaw - 28.65) < 2 && Math.Abs(pitch) < 1, $"yaw {yaw:0.0} pitch {pitch:0.0}");
    var fu2 = new OdySee.Glasses.OrientationFusion(); tt = 0;
    var tilted = new System.Numerics.Vector3(0, 9.81f * MathF.Cos(0.35f), -9.81f * MathF.Sin(0.35f)); // looking 20° up: gravity tilts towards the back
    for (int i = 0; i < 400; i++) { fu2.Update(System.Numerics.Vector3.Zero, tilted, tt); tt += 0.01; }
    var (_, pitch2, _) = new OdySee.Glasses.HeadPose(fu2.Orientation, true, default, false, 0).Euler();
    Check("orientation fusion: gravity gives pitch (20° up)", Math.Abs(pitch2 - 20) < 2, $"pitch {pitch2:0.0}");

    // glasses worn during calibration: a slow head motion is learned as "bias" (seen on a real XREAL Air: ~1.3–2 °/s yaw drift)
    var fu3 = new OdySee.Glasses.OrientationFusion(); tt = 0; var rng = new Random(7);
    System.Numerics.Vector3 Noise() => new System.Numerics.Vector3((float)(rng.NextDouble() - 0.5) * 0.004f, (float)(rng.NextDouble() - 0.5) * 0.004f, (float)(rng.NextDouble() - 0.5) * 0.004f);
    for (int i = 0; i < 500; i++) { fu3.Update(new System.Numerics.Vector3(0, 0.03f, 0) + Noise(), up, tt); tt += 0.002; }   // 1 s calibration while turning 1.7 °/s
    for (int i = 0; i < 10000; i++) { fu3.Update(Noise(), up, tt); tt += 0.002; }                                            // 20 s still
    double Yaw(OdySee.Glasses.OrientationFusion f) => new OdySee.Glasses.HeadPose(f.Orientation, true, default, false, 0).Euler().yaw;
    double y0 = Yaw(fu3); for (int i = 0; i < 1000; i++) { fu3.Update(Noise(), up, tt); tt += 0.002; }
    double drift = Math.Abs(Yaw(fu3) - y0) / 2.0;
    Check("adaptive gyro bias: a bias learned while moving decays at rest (drift < 0.1 °/s)", drift < 0.1 && Math.Abs(fu3.GyroBias.Y) < 0.003f, $"drift {drift:0.000} °/s, bias {fu3.GyroBias.Y:0.0000}");
    y0 = Yaw(fu3); for (int i = 0; i < 1500; i++) { fu3.Update(new System.Numerics.Vector3(0, 0.2f, 0) + Noise(), up, tt); tt += 0.002; } // 3 s slow turn, 11.5 °/s
    double turned = Yaw(fu3) - y0;
    Check("adaptive gyro bias: a slow real head turn is not absorbed (3 s × 11.5 °/s ≈ 34°)", Math.Abs(turned - 34.4) < 1.5, $"turned {turned:0.0}°");
    var fu4 = new OdySee.Glasses.OrientationFusion(); tt = 0;
    for (int i = 0; i < 2500; i++) { var j = i % 100 < 50 ? 0.2f : -0.2f; fu4.Update(new System.Numerics.Vector3(j, 0, j) + new System.Numerics.Vector3(0.01f, 0, 0), up, tt); tt += 0.002; } // never still
    Check("calibration finishes after 4 s even if never still", fu4.Calibrated);

    var ot = new OdySee.Glasses.OpenTrackReceiver(4311);
    ot.Apply(1, 2, 3, 25, -10, 0, 0);
    var (y3, p3, _) = ot.Current.Euler();
    Check("OpenTrack pose → yaw 25° (left), pitch -10°, position mm", Math.Abs(y3 - 25) < 0.5 && Math.Abs(p3 + 10) < 0.5 && ot.Current.PositionMm.Y == 20);
    ot.Recenter(); var (y4, _, _) = ot.Current.Euler();
    Check("recenter zeroes the pose", Math.Abs(y4) < 0.01 && ot.Current.PositionMm.Length() < 0.01f);
    ot.Dispose();
    Check("glasses matched by EDID name", OdySee.Glasses.GlassesCatalog.MatchMonitor("XREAL Air 2", "MRG")?.Vendor == "XREAL" && OdySee.Glasses.GlassesCatalog.MatchMonitor("RayNeo Air 2s", "TCL")?.Vendor == "RayNeo" && OdySee.Glasses.GlassesCatalog.MatchMonitor("DELL U2720Q", "DEL") == null);
}

Console.WriteLine("Gesture hold timer");
{
    var r = new OdySee.Hands.GestureRecognizer(); r.Settings.HoldTime = 1.5;
    OdySee.Hands.HandLandmarks Palm() => OdySee.Hands.SimulatedHand.CreatePose(0.5f, 0.45f, OdySee.Hands.HandPose.Open);
    var fired = new List<(double t, OdySee.Hands.GestureKind k)>(); float pAt075 = -1; OdySee.Hands.GestureKind? pendAt075 = null;
    for (int i = 0; i <= 120; i++)
    {
        double t = i / 60.0;
        foreach (var e in r.Process(new[] { Palm() }, t)) fired.Add((t, e.Kind));
        if (i == 45) { pAt075 = r.PendingProgress; pendAt075 = r.Pending; }
    }
    Check("hold time 1.5 s: half-way progress at 0.75 s, fires at 1.5 s", pendAt075 == OdySee.Hands.GestureKind.PalmHold && Math.Abs(pAt075 - 0.5f) < 0.05f && fired.Count == 1 && Math.Abs(fired[0].t - 1.5) < 0.05,
        $"pending {pendAt075} {pAt075:0.00}, fired {string.Join(",", fired.Select(f => f.k + "@" + f.t.ToString("0.00")))}");
    Check("after firing nothing is pending (ring completes once)", r.Pending == null);

    var r2 = new OdySee.Hands.GestureRecognizer(); r2.Settings.HoldTimes[OdySee.Hands.GestureKind.FistHold] = 0.3;
    double firedAt = -1;
    for (int i = 0; i <= 60 && firedAt < 0; i++) { double t = i / 60.0; if (r2.Process(new[] { OdySee.Hands.SimulatedHand.CreatePose(0.5f, 0.45f, OdySee.Hands.HandPose.Fist) }, t).Any()) firedAt = t; }
    Check("per-gesture hold time overrides the general one (fist 0.3 s)", Math.Abs(firedAt - 0.3) < 0.05, $"fired at {firedAt:0.00}");

    var r3 = new OdySee.Hands.GestureRecognizer(); r3.Settings.TwoHandHoldTime = 2.0; float p3 = -1;
    for (int i = 0; i <= 60; i++)
    {
        r3.Process(new[] { OdySee.Hands.SimulatedHand.CreatePose(0.3f, 0.5f, OdySee.Hands.HandPose.Fist), OdySee.Hands.SimulatedHand.CreatePose(0.7f, 0.5f, OdySee.Hands.HandPose.Fist) }, i / 60.0);
        if (i == 60) p3 = r3.PendingProgress;
    }
    Check("two-hand hold reports progress (both fists, 1 s of 2 s)", r3.Pending == OdySee.Hands.GestureKind.BothFistsHold && Math.Abs(p3 - 0.5f) < 0.05f, $"{r3.Pending} {p3:0.00}");
}

Console.WriteLine("Rigged hand model (WebXR generic hand)");
{
    Check("chirality from geometry: every pose clearly left or right, mirrored hands flip", Enum.GetValues<OdySee.Hands.HandPose>().All(p => { float a = OdySee.Hands.HandChirality.Score(OdySee.Hands.HandKinematics.Create(0.5f, 0.5f, p, 0.12f, OdySee.Hands.Handedness.Right)), c = OdySee.Hands.HandChirality.Score(OdySee.Hands.HandKinematics.Create(0.5f, 0.5f, p, 0.12f, OdySee.Hands.Handedness.Left)); return Math.Abs(a) > 0.12f && Math.Abs(a + c) < 1e-3f; }));
    string dir = AppContext.BaseDirectory; while (dir != null && !File.Exists(Path.Combine(dir, "assets", "handmodel", "right.glb"))) dir = Path.GetDirectoryName(dir);
    Check("bundled model found (assets/handmodel)", dir != null);
    if (dir != null)
    {
        foreach (var side in new[] { OdySee.Hands.Handedness.Right, OdySee.Hands.Handedness.Left })
        {
            var rig = OdySee.Hands.RiggedHand.LoadGlb(File.ReadAllBytes(Path.Combine(dir, "assets", "handmodel", side == OdySee.Hands.Handedness.Left ? "left.glb" : "right.glb")), side);
            var b = rig.BindJoints;
            System.Numerics.Vector3 N(System.Numerics.Vector3[] p) { var x = System.Numerics.Vector3.Normalize(p[11] - p[0]); var l = p[21] - p[6]; l -= System.Numerics.Vector3.Dot(l, x) * x; return System.Numerics.Vector3.Cross(x, System.Numerics.Vector3.Normalize(l)); }
            float Curl(System.Numerics.Vector3[] p) { var n = N(p); float c = 0; foreach (var f in new[] { 6, 11, 16, 21 }) c += System.Numerics.Vector3.Dot(System.Numerics.Vector3.Normalize(p[f + 3] - p[f]), n); return c / 4; }
            Check($"{side}: 1360 vertices, 25 joints, 4 weights", rig.Positions.Length == 1360 && rig.Indices.Length == 6942 && b.All(v => v.Length() > 0));
            var open = OdySee.Hands.HandKinematics.Create(0.5f, 0.5f, OdySee.Hands.HandPose.Open, 0.12f, side);
            var m = rig.SkinMatrices(open); var q = rig.LandmarksToModelSpace(open);
            var posed = b.Select((v, j) => System.Numerics.Vector3.Transform(v, m[j])).ToArray();
            float cosIdx = System.Numerics.Vector3.Dot(System.Numerics.Vector3.Normalize(posed[9] - posed[6]), System.Numerics.Vector3.Normalize(q[8] - q[5]));
            float boneLen = System.Numerics.Vector3.Distance(posed[7], posed[6]) / System.Numerics.Vector3.Distance(b[7], b[6]);
            Check($"{side}: open hand, index finger follows the tracked direction, bones keep their length", cosIdx > 0.97f && Math.Abs(boneLen - 1) < 0.001f, $"cos {cosIdx:0.000} len {boneLen:0.000}");
            // landmarks whose geometry is this side (the simulator labels hands the MediaPipe way, mirrored)
            var fist = OdySee.Hands.HandKinematics.Create(0.5f, 0.5f, OdySee.Hands.HandPose.Fist, 0.12f, side == OdySee.Hands.Handedness.Left ? OdySee.Hands.Handedness.Right : OdySee.Hands.Handedness.Left);
            Check($"{side}: geometry resolves to the {side} mesh", OdySee.Hands.HandChirality.Resolve(fist) == side);
            var mf = rig.SkinMatrices(fist);
            var pf = b.Select((v, j) => System.Numerics.Vector3.Transform(v, mf[j])).ToArray();
            Check($"{side}: fist curls the fingers towards the palm side of the mesh (handedness matches)", Curl(b) * Curl(pf) > 0 && Math.Abs(Curl(pf)) > 0.3f, $"bind {Curl(b):0.00} fist {Curl(pf):0.00}");
        }
    }
}

Console.WriteLine("Geo-11 automatic setup");
{
    Check("Unity version -> Universal Fix include", OdySee.Games.Pipelines.Geo11Setup.UnityIncludeFor("6000.2.12") == "Unity_2019_1.ini" && OdySee.Games.Pipelines.Geo11Setup.UnityIncludeFor("2018.4.1") == "Unity20171_DHR.ini"
        && OdySee.Games.Pipelines.Geo11Setup.UnityIncludeFor("5.6.7") == "Unity56_DHR.ini" && OdySee.Games.Pipelines.Geo11Setup.UnityIncludeFor("5.4.0") == "Unity55_DHR.ini" && OdySee.Games.Pipelines.Geo11Setup.UnityIncludeFor("4.7.2") == null);
    string ini = "[Include]\r\n;include = ShaderFixes\\Unity55_DHR.ini\r\ninclude = ShaderFixes\\Unity20171_DHR.ini\r\n[Other]";
    string outIni = OdySee.Games.Pipelines.Geo11Setup.ApplyUnityInclude(ini, "Unity_2019_1.ini");
    Check("d3dx.ini: exactly the chosen Unity include is enabled", outIni.Contains("\ninclude = ShaderFixes\\Unity_2019_1.ini") && outIni.Contains(";include = ShaderFixes\\Unity20171_DHR.ini") && outIni.Contains(";include = ShaderFixes\\Unity55_DHR.ini"), outIni);
    var imp = OdySee.Games.Pipelines.Geo11Setup.ImportNames(System.IO.Path.Combine(Environment.SystemDirectory, "notepad.exe"));
    Check("PE import parser reads real import tables", imp.Contains("USER32.dll"), string.Join(",", imp));
    Check("PE bitness", OdySee.Games.Pipelines.Geo11Setup.ExeBits(System.IO.Path.Combine(Environment.SystemDirectory, "notepad.exe")) == 64);
}

Console.WriteLine("In-game layer link (shared memory)");
{
    const int fakePid = 987654;   // the self-test plays the layer's part under a pid no game has
    using var map = OdySee.Games.Layer.LayerLink.CreateForTest(fakePid);
    OdySee.Games.Layer.LayerLink.WriteTestUniform(map, 0, "Depth Map Adjust", 7.5f, 1, 250);
    using var link = OdySee.Games.Layer.LayerLink.Open(fakePid);
    Check("layer link opens a valid mapping", link != null);
    Check("no layer for an unknown process", OdySee.Games.Layer.LayerLink.Open(fakePid + 1) == null);
    if (link != null)
    {
        link.WriteControl(new OdySee.Games.Layer.LayerControl { Enable3D = false, SwapEyes = true, Lens = true, LatencyFrames = 9, Separation = 42.5f, Convergence = 1.25f });
        var c = link.ReadControl();
        Check("control round trip (latency clamped to 4)", !c.Enable3D && c.SwapEyes && c.LatencyFrames == 4 && c.Separation == 42.5f && c.Convergence == 1.25f);
        using var raw = map.CreateViewAccessor(0, OdySee.Games.Layer.LayerLink.Size);
        Check("control sequence bumped", raw.ReadInt32(16) == 1);
        link.SetUniform(0, 9f);
        Check("uniform request written (seq, index, value)", raw.ReadInt32(16 + 32) == 1 && raw.ReadInt32(16 + 36) == 0 && raw.ReadSingle(16 + 40) == 9f);
        var st = link.ReadStatus();
        Check("status: uniform read with label and range", st.UniformCount == 1 && st.Uniforms[0].Label == "Depth Map Adjust" && st.Uniforms[0].Value == 7.5f && st.Uniforms[0].Max == 250f);
    }
    string dm = OdySee.Games.Layer.Geo11Keys.AddInclude("[Include]\r\ninclude = ShaderFixesDM\\hotkeys.ini\r\n[Device]\r\n");
    Check("Geo-11: OdySee folder included once, no second include line (Geo-11 warns about duplicates)", dm.Contains(@"include_recursive = ShaderFixesDM\OdySee") && OdySee.Games.Layer.Geo11Keys.AddInclude(dm) == dm && System.Text.RegularExpressions.Regex.Matches(dm, @"^include\s*=", System.Text.RegularExpressions.RegexOptions.Multiline).Count == 1, dm);
    string keys = OdySee.Games.Layer.Geo11Keys.Ini;
    Check("Geo-11 key ini: absolute values from held bit keys, applied in presets", keys.Contains("key = VK_F13") && !keys.Contains("no_modifiers") && keys.Contains("type = hold") && keys.Contains("$os9 * 51.2") && keys.Contains("$oc9 * 5.12") && keys.Contains("preset = PresetOdySeeConvergence"));
    var enc = OdySee.Games.Layer.Geo11Keys.Encode(4.5f, 0.1f, new ushort[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 }, 99);
    Check("Geo-11 value encoding: 4.5 % = 45 = bits 0,2,3,5 + apply", string.Join(",", enc) == "1,3,4,6,99", string.Join(",", enc));
    Check("Geo-11 key ini: convergence up to 81.91 (13 bits, top bit 40.96 on 0x9C)", keys.Contains("$oc12 * 40.96") && keys.Contains("key = 0x9C") && OdySee.Games.Layer.Geo11Keys.ConvMax > 81.9f && OdySee.Games.Layer.Geo11Keys.ConvMax < 81.92f);
    var enc13 = OdySee.Games.Layer.Geo11Keys.Encode(50f, 0.01f, Enumerable.Range(1, 13).Select(i => (ushort)i).ToArray(), 99);
    Check("Geo-11 value encoding: convergence 50 = 5000 = bits 3,7,8,9,12 + apply", string.Join(",", enc13) == "4,8,9,10,13,99", string.Join(",", enc13));
    string ui = OdySee.Games.Layer.Geo11Keys.UserIniWith("[Constants]\r\npre persist separation = 8\r\npre persist dm_popout_bias = 0.02\r\n", 42, 1.5f);
    Check("Geo-11 save: values replaced, other persisted entries kept", ui.Contains("pre persist separation = 42") && ui.Contains("pre persist convergence = 1.5") && ui.Contains("dm_popout_bias = 0.02") && !ui.Contains("= 8"), ui);
    string tmpGeo = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "odysee-geo11-" + Environment.ProcessId);
    System.IO.Directory.CreateDirectory(tmpGeo);
    System.IO.File.WriteAllText(System.IO.Path.Combine(tmpGeo, "d3dxdm.ini"), "[Stereo]\r\ndm_convergence = 3.0\r\ndm_separation = 80\r\n");
    System.IO.File.WriteAllText(System.IO.Path.Combine(tmpGeo, "d3dx_user.ini"), "[Constants]\r\npre persist separation = 8\r\npre persist convergence = 3.49681664\r\n");
    var gk = new OdySee.Games.Layer.Geo11Keys(tmpGeo);
    Check("Geo-11 values: saved values win over the defaults", gk.Separation == 8f && Math.Abs(gk.Convergence - 3.4968f) < 0.001f, gk.Separation + " / " + gk.Convergence);
    try { System.IO.Directory.Delete(tmpGeo, true); } catch { }
    string ini = OdySee.Games.Layer.OdySeeLayer.LocalIni("ReShade64.dll", "SuperDepth3D.fx");
    Check("layer ini names the next layer and the shader", ini.Contains("chain=ReShade64.dll") && ini.Contains("reshade_effect_files=SuperDepth3D.fx"));
}

try { Directory.Delete(tmp, true); } catch { }

Console.WriteLine();
Console.WriteLine($"{passes} passed, {failures} failed");
static bool Throws(Action a) { try { a(); return false; } catch { return true; } }
return failures;
