using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using OdySee.Bus;
using OdySee.Ddc;
using OdySee.Diagnostics;
using OdySee.Emulation;
using OdySee.Hub;
using OdySee.Proxy;
using OdySee.Sr;
using OdySee.Usb;

namespace OdySee.Cli
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help") return Help();
            try
            {
                switch (args[0].ToLowerInvariant())
                {
                    case "probe": return Probe();
                    case "status": return Status();
                    case "3d": return ThreeD(args);
                    case "watch": return Watch();
                    case "trace": return Trace();
                    case "send": return SendRaw(args);
                    case "watchdog": return Watchdog(args);
                    case "proxy": return Proxy(args);
                    case "ddc": return Ddc(args);
                    case "scsi": return Scsi(args);
                    case "lens": return Lens(args);
                    case "hub": return HubCmd(args);
                    case "emulate": return Emulate();
                    case "bus": return BusDump(args);
                    case "games": return Games(args);
                    case "displays": return DisplaysCmd();
                    case "srtune": return SrTune(args);
                    case "brightness": return BrightnessCmd(args);
                    case "camera": return CameraCmd(args);
                    case "tracker": return TrackerCmd(args);
                    case "glasses": return GlassesCmd(args);
                    default: Console.Error.WriteLine("unknown command: " + args[0]); return Help();
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("error: " + ex.Message); return 1; }
        }

        private static int Help()
        {
            Console.WriteLine(@"odysee: unofficial Samsung Odyssey 3D control tool (OdySee)

  probe                      what is installed / running / reachable
  status                     ask the MTK proxy for device + 3D state
  3d on|off|get              switch the panel's 3D (lenticular lens) mode via the proxy
  watch                      print every proxy broadcast (monitor notifications) live
  trace                      print the proxy's UDP debug mirror (127.0.0.1:9001)
  send <payload>             send a raw bus payload, e.g. ""PC2MON:CMD:Get3dFlag""
  watchdog <ms> [mode]       PC2MON:CMD:wakeupWatchdog <ms> <mode> (mode 3 = keep 3D)
  proxy start|stop|status    manage the official 32-bit mtkDeviceProxy.exe
  ddc list                   list DDC/CI monitors
  ddc caps <idx>             capability string + parsed VCP table
  ddc get <idx> <vcp-hex>    read a VCP value      (e.g. ddc get 0 10)
  ddc set <idx> <vcp-hex> <value>                  (e.g. ddc set 0 10 70)
  ddc dump <idx>             read every advertised VCP code
  scsi list                  list storage-class devices (find the monitor's MTK USB function)
  scsi status <path>         EXPERIMENTAL direct E9 60 status read (admin)
  scsi 3d <path> on|off      EXPERIMENTAL direct E9 61 (admin)
  lens on|off                ask the LeiaSR platform (lens hint) to switch 3D
  hub status|settings <...>  talk to the official Odyssey3DHubService pipe
  emulate                    run a software monitor+proxy on the bus (dev without hardware)
");
            return 0;
        }

        private static int Probe()
        {
            Console.WriteLine("Hub install      : " + (HubInstallation.HubDir ?? "not found"));
            Console.WriteLine("Proxy exe        : " + (HubInstallation.ProxyExe ?? "-"));
            Console.WriteLine("LeiaSR platform  : " + (HubInstallation.SrPlatformInstalled ? SrPlatform.InstallDir : "not installed"));
            Console.WriteLine("Official procs   : " + string.Join(", ", HubInstallation.Running().Select(p => p.ProcessName + "#" + p.Id).DefaultIfEmpty("none")));
            Console.WriteLine("Bus RHub2LFD     : " + (BusRegistry.Exists(ProxyProtocol.Bus) ? "present" : "absent"));
            if (BusRegistry.Exists(ProxyProtocol.Bus))
                using (var r = BusRegistry.OpenOrCreate(ProxyProtocol.Bus)) Console.WriteLine("  nodes          : " + string.Join(", ", r.Nodes));
            foreach (var bus in new[] { "LFD2RHub", "TransHub" })
                Console.WriteLine("Bus " + bus.PadRight(12) + " : " + (BusRegistry.Exists(bus) ? "present" : "absent"));
            Console.WriteLine("User data        : " + HubInstallation.UserDataDir);
            Console.WriteLine("DDC/CI monitors  :");
            foreach (var m in DdcMonitor.Enumerate()) using (m) Console.WriteLine("  " + m);
            Console.WriteLine("USB storage-class candidates:");
            foreach (var c in MtkScsiDevice.Enumerate().Where(c => c.BusType == "USB"))
                Console.WriteLine("  " + (MtkScsiDevice.LooksLikeMonitor(c) ? "* " : "  ") + c);
            return 0;
        }

        private static ProxyClient Client()
        {
            if (!ProxyClient.BusExists()) Console.Error.WriteLine("note: bus RHub2LFD does not exist yet; is mtkDeviceProxy running? (odysee proxy start)");
            return new ProxyClient("OdySeeCli" + Environment.ProcessId);
        }

        private static int Status()
        {
            using var c = Client();
            Console.WriteLine("proxy  : " + (c.CheckProxyAsync().Result ? "ready" : "no answer"));
            var d = c.CheckDeviceAsync().Result;
            Console.WriteLine("device : " + (d == null ? "no answer" : d.Value ? "ready" : "NOT responding (USB upstream cable? standby?)"));
            var t = c.Get3DAsync().Result;
            Console.WriteLine("3D     : " + (t == null ? "unknown" : t.Value ? "ON" : "off"));
            Console.WriteLine("state  : " + c.State);
            return d == true ? 0 : 2;
        }

        private static int ThreeD(string[] a)
        {
            if (a.Length < 2) return Help();
            using var c = Client();
            if (a[1] == "get") { var g = c.Get3DAsync().Result; Console.WriteLine(g == null ? "unknown" : g.Value ? "on" : "off"); return g == null ? 2 : 0; }
            bool on = a[1] == "on" || a[1] == "1";
            var r = c.Set3DAsync(on).Result;
            Console.WriteLine("3D -> " + (r == null ? "no confirmation" : r.Value ? "ON" : "off"));
            return r == on ? 0 : 2;
        }

        private static int Watch()
        {
            using var c = Client();
            c.MessageReceived += e => Console.WriteLine($"{e.Timestamp:HH:mm:ss.fff}  {e.Raw,-48} -> {e}");
            Console.WriteLine("listening as node '" + c.NodeName + "' on bus RHub2LFD (Ctrl+C to stop)");
            WaitForCtrlC();
            return 0;
        }

        private static int Trace()
        {
            using var t = new UdpTraceListener();
            t.Line += (ts, l) => Console.WriteLine($"{ts:HH:mm:ss.fff}  {l}");
            Console.WriteLine("listening on udp 127.0.0.1:9001 (Ctrl+C to stop)");
            WaitForCtrlC();
            return 0;
        }

        private static int SendRaw(string[] a)
        {
            using var c = Client();
            c.MessageReceived += e => Console.WriteLine("<- " + e.Raw);
            c.SendRaw(string.Join(" ", a.Skip(1)));
            Thread.Sleep(1500);
            return 0;
        }

        private static int Watchdog(string[] a)
        {
            using var c = Client();
            c.MessageReceived += e => Console.WriteLine("<- " + e.Raw);
            c.KickWatchdog(int.Parse(a[1], CultureInfo.InvariantCulture), a.Length > 2 ? int.Parse(a[2], CultureInfo.InvariantCulture) : 3);
            Thread.Sleep(1000);
            return 0;
        }

        private static int Proxy(string[] a)
        {
            string sub = a.Length > 1 ? a[1] : "status";
            if (sub == "start") { var p = HubInstallation.StartProxy(a.Length > 2 ? string.Join(" ", a.Skip(2)) : ""); Console.WriteLine("started mtkDeviceProxy pid " + p.Id); return 0; }
            if (sub == "stop") { int n = 0; foreach (var p in System.Diagnostics.Process.GetProcessesByName("mtkDeviceProxy")) { p.Kill(); n++; } Console.WriteLine("stopped " + n); return 0; }
            Console.WriteLine(HubInstallation.ProxyRunning ? "running" : "not running");
            return 0;
        }

        private static int Ddc(string[] a)
        {
            var mons = DdcMonitor.Enumerate();
            try
            {
                string sub = a.Length > 1 ? a[1] : "list";
                if (sub == "list") { foreach (var m in mons) Console.WriteLine(m); return 0; }
                var mon = mons[int.Parse(a[2], CultureInfo.InvariantCulture)];
                switch (sub)
                {
                    case "caps":
                        var caps = mon.GetCapabilities();
                        Console.WriteLine(caps.Raw);
                        foreach (var kv in caps.VcpCodes)
                            Console.WriteLine($"  0x{kv.Key:X2} {Vcp.Name(kv.Key),-36} {(kv.Value.Count > 0 ? "values: " + string.Join(" ", kv.Value.Select(v => v.ToString("X2"))) : "")}");
                        return 0;
                    case "get": Console.WriteLine(mon.Get(byte.Parse(a[3], NumberStyles.HexNumber))); return 0;
                    case "set": mon.Set(byte.Parse(a[3], NumberStyles.HexNumber), uint.Parse(a[4], CultureInfo.InvariantCulture)); Console.WriteLine("ok"); return 0;
                    case "dump":
                        foreach (var code in mon.GetCapabilities().VcpCodes.Keys)
                            Console.WriteLine(mon.TryGet(code, out var v) ? "  " + v : $"  0x{code:X2} {Vcp.Name(code)}: <no reply>");
                        return 0;
                }
                return Help();
            }
            finally { foreach (var m in mons) m.Dispose(); }
        }

        private static int Scsi(string[] a)
        {
            string sub = a.Length > 1 ? a[1] : "list";
            if (sub == "list") { foreach (var c in MtkScsiDevice.Enumerate()) Console.WriteLine((MtkScsiDevice.LooksLikeMonitor(c) ? "* " : "  ") + c); return 0; }
            var cand = MtkScsiDevice.Describe(a[2]);
            if (!MtkScsiDevice.LooksLikeMonitor(cand) && !a.Contains("--force"))
            { Console.Error.WriteLine("refusing: " + a[2] + " does not look like the monitor (" + cand + "). Add --force if you are sure."); return 3; }
            using var d = new MtkScsiDevice(a[2]);
            if (sub == "status") { var s = d.GetStatus(); Console.WriteLine(s + "  scsiStatus=" + d.LastScsiStatus); return 0; }
            if (sub == "3d") { d.Set3D(a[3] == "on"); Console.WriteLine("sent; scsiStatus=" + d.LastScsiStatus + "; now " + d.GetStatus()); return 0; }
            return Help();
        }

        private static int Lens(string[] a)
        {
            if (!SrPlatform.IsAvailable) { Console.Error.WriteLine(SrPlatform.LoadError); return 2; }
            using var sr = new SrPlatform();
            if (a.Length > 1 && a[1] == "off") sr.DisableLens(); else sr.EnableLens();
            Console.WriteLine("lens hint sent; keeping the context alive for 5 s (hints are released with the context)");
            Thread.Sleep(5000);
            return 0;
        }

        private static int HubCmd(string[] a)
        {
            string sub = a.Length > 1 ? a[1] : "status";
            HubPipeClient p = null;
            try { p = new HubPipeClient(); p.LineReceived += l => Console.WriteLine("<- " + l); }
            catch (Exception ex) when (sub == "set") { Console.WriteLine("service pipe not available (" + ex.Message + "): only the settings file is changed; restart the official Hub UI to apply"); }
            using var _p = p;
            if (sub == "status") p.RequestDeviceStatus();
            else if (sub == "raw") p.Send(int.Parse(a[2]), int.Parse(a[3]), a.Length > 4 ? a[4] : "");
            else if (sub == "set")
            {
                // hub set IsAutoConvert=0 IsStandardVideo=1 … : current values from SettingsInfo.json, changed keys pushed via OH/4/11,
                // the file updated too (backup .bak) so the official UI shows the same values
                string file = System.IO.Path.Combine(HubInstallation.UserDataDir, "SettingsData", "SettingsInfo.json");
                var root = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(file));
                var st = root["Settings"].AsObject();
                foreach (var kv in a.Skip(2))
                {
                    var parts = kv.Split('=', 2);
                    if (parts.Length != 2 || !st.ContainsKey(parts[0])) { Console.Error.WriteLine("unknown setting: " + kv); return 2; }
                    st[parts[0]] = int.TryParse(parts[1], out int iv) && st[parts[0]].GetValueKind() == System.Text.Json.JsonValueKind.Number ? iv : parts[1];
                }
                string S(string k) => st[k]?.ToString();
                bool B(string k) => S(k) == "1";
                var s = new HubSettings
                {
                    OverlayKey = S("CurrOverlayKey"), ThreeDModeKey = S("Curr3DModeKey"), DepthMinusKey = S("Curr3DDepthNegKey"), DepthPlusKey = S("Curr3DDepthPosKey"),
                    PopoutMinusKey = S("Curr3DPopoutNegKey"), PopoutPlusKey = S("Curr3DPopoutPosKey"), Language = S("Language"), CursorType = int.Parse(S("CursorType")),
                    ConvertVideoTo3D = B("IsConvertVideoTo3D"), AutoGameScan = B("IsAutoGameScan"), AutoRun = B("IsAutoRun"), AutoConvert = B("IsAutoConvert"), StandardVideo = B("IsStandardVideo"),
                };
                if (p != null) { p.ApplySettings(s); Console.WriteLine("-> OH/4/11/" + s.ToPayload()); }
                System.IO.File.Copy(file, file + ".bak", true);
                System.IO.File.WriteAllText(file, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
                Console.WriteLine("updated " + file + " (backup .bak)");
            }
            Thread.Sleep(2000);
            return 0;
        }

        private static int Emulate()
        {
            using var emu = new ProxyEmulator();
            emu.Log += l => Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff}  {l}");
            Console.WriteLine("software monitor+proxy running as node LFD on bus RHub2LFD. keys: p=pivot toggle, o=power off, n=power on, q=quit");
            Thread.Sleep(200);
            emu.AnnouncePowerOn();
            while (true)
            {
                var k = Console.ReadKey(true).KeyChar;
                if (k == 'q') break;
                if (k == 'p') emu.SimulatePivot(!emu.Pivot);
                if (k == 'o') emu.SimulatePowerOff();
                if (k == 'n') emu.AnnouncePowerOn();
            }
            return 0;
        }

        /// <summary>srtune show | apply &lt;json-file&gt; | preset &lt;hz&gt; | restore-defaults | restore-backup [dir]  (writes need admin)</summary>
        private static int SrTune(string[] a)
        {
            var T = typeof(OdySee.Games.Tuning.SrTuning);
            string sub = a.Length > 1 ? a[1] : "show";
            var files = OdySee.Games.Tuning.SrTuning.Locate(a.FirstOrDefault(x => x.StartsWith("--product="))?.Substring(10) ?? "ET");
            Console.WriteLine("player.ini : " + (files.PlayerIni ?? "not found"));
            Console.WriteLine("ft_user.ini: " + (files.TrackerIni ?? "not found"));
            if (sub == "show") { Console.WriteLine(OdySee.Games.Tuning.SrTuning.Read(files)); return files.PlayerExists || files.TrackerExists ? 0 : 2; }
            if (!files.PlayerExists && !files.TrackerExists) { Console.Error.WriteLine("No LeiaSR tuning files found (is the SR runtime installed?)"); return 2; }
            if (!OdySee.Games.Tuning.SrTuning.IsAdmin()) { Console.Error.WriteLine("Administrator rights required"); return 5; }
            OdySee.Games.Tuning.SrTuningValues v = sub switch
            {
                "apply" => System.Text.Json.JsonSerializer.Deserialize<OdySee.Games.Tuning.SrTuningValues>(System.IO.File.ReadAllText(a[2])),
                "preset" => new() { PredictionTimeS = OdySee.Games.Tuning.SrTuningValues.SuggestedPrediction(int.Parse(a[2])) },
                "restore-defaults" => OdySee.Games.Tuning.SrTuningValues.SamsungDefaults(),
                _ => null,
            };
            if (sub == "restore-backup")
            {
                string dir = a.Length > 2 ? a[2] : OdySee.Games.Tuning.SrTuning.LatestBackup();
                if (dir == null) { Console.Error.WriteLine("no backup"); return 2; }
                OdySee.Games.Tuning.SrTuning.RestoreBackup(dir, files, Console.WriteLine); return 0;
            }
            if (v == null) { Console.Error.WriteLine("usage: srtune show | apply <json> | preset <hz> | restore-defaults | restore-backup [dir]"); return 1; }
            OdySee.Games.Tuning.SrTuning.ApplyDirect(files, v, Console.WriteLine);
            Console.WriteLine("now: " + OdySee.Games.Tuning.SrTuning.Read(files));
            return 0;
        }

        /// <summary>brightness list | get | set &lt;0-100&gt; | step &lt;+/-n&gt;  (DDC/CI monitors + Windows internal panel)</summary>
        private static int BrightnessCmd(string[] a)
        {
            using var svc = new OdySee.Displays.BrightnessService(pollMs: 60000);
            foreach (var t in svc.Targets) Console.WriteLine((t == svc.Current ? "* " : "  ") + $"{t.Kind,-8} {t.Name}  [{t.Id}]");
            if (svc.Current == null) { Console.WriteLine("no brightness-capable display found (DDC/CI off, or a TV without DDC/CI)"); return 2; }
            string sub = a.Length > 1 ? a[1] : "get";
            if (sub == "set") svc.Current.SetPercent(int.Parse(a[2]));
            else if (sub == "step") svc.Current.SetPercent((svc.Current.GetPercent() ?? 50) + int.Parse(a[2]));
            Console.WriteLine("brightness: " + (svc.Current.GetPercent()?.ToString() ?? "?") + " %");
            return 0;
        }

        /// <summary>camera list | probe [index] | fps [index|shared] | snap [index|shared] [file.bmp]</summary>
        private static int CameraCmd(string[] a)
        {
            var cams = OdySee.Camera.MfCamera.Enumerate();
            string sub = a.Length > 1 ? a[1] : "list";
            // the eye tracker's shared frames: camera access while 3D and eye tracking keep running
            bool shared = OdySee.Camera.SrTrackerCamera.IsAvailable(out string sharedWhy);
            if (shared) cams.Insert(0, OdySee.Camera.SrTrackerCamera.Info);
            if (sub == "list")
            {
                foreach (var c in cams) Console.WriteLine($"[{(c.IsSharedTracker ? "shared" : c.Index.ToString())}] {c}\n      {c.SymbolicLink}");
                if (!shared) Console.WriteLine("[shared] not available: " + sharedWhy);
                if (cams.Count == 0) Console.WriteLine("no cameras found");
                return 0;
            }
            OdySee.Camera.CameraInfo Pick(int argi) => a.Length > argi && a[argi] == "shared" ? cams.FirstOrDefault(c => c.IsSharedTracker)
                : a.Length > argi && int.TryParse(a[argi], out int ix) ? cams.FirstOrDefault(c => !c.IsSharedTracker && c.Index == ix)
                : (OdySee.Camera.SrTrackerCamera.IsLive() ? cams.FirstOrDefault(c => c.IsSharedTracker) : null) ?? cams.FirstOrDefault(c => c.IsOdysseyTracker) ?? cams.FirstOrDefault();
            OdySee.Camera.ICameraSource OpenCam(OdySee.Camera.CameraInfo ci) => ci.IsSharedTracker ? OdySee.Camera.SrTrackerCamera.Open() : OdySee.Camera.MfCamera.Open(ci);
            if (sub == "probe")
            {
                var pc = a.Length > 2 && int.TryParse(a[2], out int pi) ? cams.FirstOrDefault(c => !c.IsSharedTracker && c.Index == pi) : cams.FirstOrDefault(c => c.IsOdysseyTracker) ?? cams.FirstOrDefault(c => !c.IsSharedTracker);
                Console.WriteLine(pc == null ? "no camera" : pc.Name + ": " + OdySee.Camera.MfCamera.ProbeNative(pc));
                return 0;
            }
            if (sub == "fps")
            {
                var fc = Pick(2);
                if (fc == null) { Console.WriteLine("no camera"); return 2; }
                using var cm = OpenCam(fc);
                Console.WriteLine(fc.Name);
                int frames = 0; string err = null;
                cm.FrameArrived += _ => System.Threading.Interlocked.Increment(ref frames);
                cm.Failed += ex => err = ex.Message;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int s = 1; s <= 5; s++) { System.Threading.Thread.Sleep(1000); Console.WriteLine($"{s}s: {frames} frames{(err != null ? "  ERROR " + err : "")}"); }
                Console.WriteLine($"avg {frames / sw.Elapsed.TotalSeconds:0.0} fps");
                return err == null ? 0 : 3;
            }
            if (sub != "snap") return Help();
            var cam = Pick(2);
            if (cam == null) { Console.Error.WriteLine("no camera"); return 2; }
            string file = a.Length > 3 ? a[3] : System.IO.Path.Combine(Environment.CurrentDirectory, "odysee-camera.bmp");
            using var mf = OpenCam(cam);
            Console.WriteLine($"{cam.Name}: {mf.Width}x{mf.Height} (native {mf.NativeFormat})");
            var got = new System.Threading.ManualResetEventSlim(); OdySee.Camera.CameraFrame frame = null; int n = 0;
            mf.FrameArrived += f => { if (++n >= 5) { frame = f; got.Set(); } }; // skip first frames (auto exposure)
            mf.Failed += ex => { Console.Error.WriteLine(ex.Message); got.Set(); };
            if (!got.Wait(8000) || frame == null) { Console.Error.WriteLine("no frame received"); return 3; }
            WriteBmp(file, frame);
            Console.WriteLine("saved " + file);
            return 0;
        }

        private static void WriteBmp(string path, OdySee.Camera.CameraFrame f)
        {
            using var fs = System.IO.File.Create(path); using var w = new System.IO.BinaryWriter(fs);
            int size = f.Bgra.Length;
            w.Write((ushort)0x4D42); w.Write(54 + size); w.Write(0); w.Write(54);
            w.Write(40); w.Write(f.Width); w.Write(-f.Height); w.Write((ushort)1); w.Write((ushort)32); w.Write(0); w.Write(size); w.Write(2835); w.Write(2835); w.Write(0); w.Write(0);
            w.Write(f.Bgra);
        }

        /// <summary>tracker status | pause | resume  (LeiaSR "SR Eye Tracker" service; pause/resume need admin)</summary>
        /// <summary>odysee glasses [seconds | raw [interface] | mode &lt;n&gt;]: XREAL Air HID check, raw dump, live orientation.</summary>
        private static int GlassesCmd(string[] a)
        {
            foreach (var d in OdySee.Glasses.Hid.Enumerate(OdySee.Glasses.XrealAir.Vid))
            {
                string caps;
                try { var (h, i, o) = OdySee.Glasses.Hid.Open(d.Path); h.Dispose(); caps = $"in {i} / out {o} bytes"; } catch (Exception ex) { caps = ex.Message; }
                Console.WriteLine($"  pid {d.Pid:X4} mi {d.Interface}  {caps}");
            }
            if (a.Length > 1 && a[1] == "raw")
            {
                int want = a.Length > 2 ? int.Parse(a[2], CultureInfo.InvariantCulture) : 3;
                var dev = OdySee.Glasses.Hid.Enumerate(OdySee.Glasses.XrealAir.Vid).Find(d => d.Interface == want);
                var (h, inLen, outLen) = OdySee.Glasses.Hid.Open(dev.Path);
                using var fs = new System.IO.FileStream(h, System.IO.FileAccess.ReadWrite, 1, false);
                if (want == 3)
                {
                    var pk = OdySee.Glasses.XrealAir.BuildImuPacket(0x19, new byte[] { 1 });
                    var r = new byte[outLen]; Array.Copy(pk, 0, r, 1, Math.Min(pk.Length, outLen - 1)); fs.Write(r, 0, outLen);
                }
                var buf = new byte[inLen];
                for (int k = 0; k < 8; k++) { int n = fs.Read(buf, 0, buf.Length); Console.WriteLine($"{n,3}: " + BitConverter.ToString(buf, 0, Math.Min(n, 64))); }
                return 0;
            }
            using var x = OdySee.Glasses.XrealAir.Open();
            Console.WriteLine($"{x.Name}: available={x.IsAvailable} · {x.Status}");
            if (!x.IsAvailable) return 1;
            if (a.Length > 2 && a[1] == "mode") { Console.WriteLine("set mode: " + x.SetDisplayMode((OdySee.Glasses.XrealDisplayMode)byte.Parse(a[2], CultureInfo.InvariantCulture)) + " · " + x.Status); Thread.Sleep(500); return 0; }
            double secs = a.Length > 1 && double.TryParse(a[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 6;
            var sw = System.Diagnostics.Stopwatch.StartNew(); long last = 0; bool centered = false;
            while (sw.Elapsed.TotalSeconds < secs)
            {
                Thread.Sleep(500);
                if (!centered && sw.Elapsed.TotalSeconds > 5) { x.Recenter(); centered = true; Console.WriteLine("---- recentered"); }
                var p = x.Current; var e = p.Euler();
                long n = x.Reports;
                Console.WriteLine($"{sw.Elapsed.TotalSeconds,5:0.0}s  reports {n} (+{(n - last) * 2}/s)  valid {p.HasOrientation}  yaw {e.yaw,7:0.0}  pitch {e.pitch,7:0.0}  roll {e.roll,7:0.0}  · {x.Status}");
                last = n;
            }
            return 0;
        }

        private static int TrackerCmd(string[] a)
        {
            string sub = a.Length > 1 ? a[1] : "status";
            string key = OdySee.Camera.EyeTrackerService.ServiceKey();
            if (key == null) { Console.WriteLine("SR Eye Tracker service not installed"); return 2; }
            if (sub == "pause") return OdySee.Camera.EyeTrackerService.Stop() ? 0 : 5;
            if (sub == "resume") return OdySee.Camera.EyeTrackerService.Start() ? 0 : 5;
            Console.WriteLine(key + ": " + OdySee.Camera.EyeTrackerService.State());
            return 0;
        }

        private static int DisplaysCmd()
        {
            foreach (var m in OdySee.Displays.MonitorIdentity.Enumerate()) Console.WriteLine("monitor  " + m);
            foreach (var r in OdySee.Displays.SrRuntimeLocator.FindAll()) Console.WriteLine("runtime  " + r);
            if (OdySee.Displays.SrRuntimeLocator.FindAll().Count == 0) Console.WriteLine("runtime  none (Samsung: installed by the Odyssey 3D Hub after setup)");
            return 0;
        }

        private static string ProfilesDir() =>
            System.IO.Path.Combine(AppContext.BaseDirectory, "profiles") is var p && System.IO.Directory.Exists(p) ? p
            : System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\..\profiles"));
        private static string UserProfilesDir() => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OdySee", "profiles");

        private static int Games(string[] a)
        {
            string sub = a.Length > 1 ? a[1] : "scan";
            var lib = new OdySee.Games.Library.GameLibrary().ScanAll(Console.WriteLine);
            var db = OdySee.Games.Profiles.ProfileDatabase.Load(ProfilesDir(), UserProfilesDir());
            foreach (var e in db.Errors) Console.WriteLine("profile error: " + e);
            if (sub == "scan")
            {
                foreach (var g in lib)
                {
                    var p = db.Find(g);
                    Console.WriteLine($"  {g.Key,-28} {g.Title,-44} {(p == null ? "" : "profile: " + string.Join("/", p.Modes.Select(m => m.Type)))}");
                }
                Console.WriteLine($"{lib.Count} games, {db.All.Count} profiles loaded");
                return 0;
            }
            if (sub == "compat")
            {
                // games compat [file.md]: 3D layer per installed game, plus the full community list mapped to OdySee's layers
                var C = typeof(OdySee.Games.Compatibility.LayerAdvisor);
                var rows = new List<(string title, OdySee.Games.Compatibility.SupportInfo info)>();
                foreach (var g in lib)
                {
                    var prof = db.Find(g);
                    var exe = OdySee.Games.Pipelines.GameExeResolver.Resolve(g, prof);
                    rows.Add((g.Title, OdySee.Games.Compatibility.LayerAdvisor.Advise(g, prof, exe)));
                }
                foreach (var (title, i) in rows)
                    Console.WriteLine($"  {title,-44} {OdySee.Games.Compatibility.SupportInfo.Label(i.Layer),-17} {(i.AntiCheat ? "[" + i.AntiCheatName + "] " : "")}{i.Api} ({i.Source}) — {i.Reason}");
                string md = a.Length > 2 ? a[2] : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OdySee", "compatibility.md");
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("# OdySee game compatibility (this PC)").AppendLine();
                sb.AppendLine($"Generated {DateTime.Now:yyyy-MM-dd HH:mm} by `odysee games compat`. Layer order: Native → Geo-11 → OGL3D / VK3D / DX12_3D → AI 2D → 3D (last resort).").AppendLine();
                sb.AppendLine("## Installed games").AppendLine().AppendLine("| Game | 3D layer | API / engine | Decided by | Anti-cheat | Why |").AppendLine("|---|---|---|---|---|---|");
                foreach (var (title, i) in rows.OrderBy(r => r.info.Layer).ThenBy(r => r.title))
                    sb.AppendLine($"| {title} | {OdySee.Games.Compatibility.SupportInfo.Label(i.Layer)} | {i.Api} | {i.Source} | {i.AntiCheatName ?? "—"} | {i.Reason} |");
                var all = OdySee.Games.Compatibility.CandidateList.All;
                if (all.Count > 0)
                {
                    string L(string m) => (m ?? "").ToLowerInvariant() switch { "unity" or "ue4" or "dx11" or "dx9" => "Geo-11", "opengl" => "OGL3D", "vulkan" => "VK3D", "dx12" => "DX12_3D", "tridef" => "TriDef (needs TriDef 3D) / AI", _ => "AI 2D → 3D" };
                    sb.AppendLine().AppendLine($"## Community list ({all.Count} games)").AppendLine();
                    sb.AppendLine("From the Geo Gaming Hub candidate list (PCGamingWiki data, community status), mapped to OdySee's layers. Loaded from your downloaded layer pack.").AppendLine();
                    sb.AppendLine("| Game | 3D layer | Method | API | Bits | Status |").AppendLine("|---|---|---|---|---|---|");
                    foreach (var c in all.OrderBy(c => c.PcgwPage ?? c.Title))
                        sb.AppendLine($"| {(c.PcgwPage ?? c.Title)?.Replace("|", "/")} | {L(c.Method)} | {c.Method} | {c.Api?.Replace("|", "/")} | {c.Bits} | {c.Status} |");
                }
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(md));
                System.IO.File.WriteAllText(md, sb.ToString());
                Console.WriteLine("written " + md);
                return 0;
            }
            if (sub == "geo11")
            {
                // games geo11: what the automatic Geo-11 setup would install for each game (nothing is changed)
                Console.WriteLine("geo-11_SR " + (OdySee.Games.Pipelines.Geo11Setup.IsDownloaded ? "ready at " + OdySee.Games.Pipelines.Geo11Setup.PackageRoot : "not downloaded"));
                foreach (var g in lib)
                {
                    var exe = OdySee.Games.Pipelines.GameExeResolver.Resolve(g, db.Find(g));
                    if (exe == null) { Console.WriteLine($"  {g.Title,-44} exe not found"); continue; }
                    var (kind, bits, uv, target) = OdySee.Games.Pipelines.Geo11Setup.Detect(exe);
                    var pkg = OdySee.Games.Pipelines.Geo11Setup.PackageDir(kind, bits);
                    string extra = kind == OdySee.Games.Pipelines.Geo11Setup.Kind.Unity ? $" Unity {uv} -> {OdySee.Games.Pipelines.Geo11Setup.UnityIncludeFor(uv)}" : "";
                    Console.WriteLine($"  {g.Title,-44} {kind,-6} {bits}-bit{extra}  {(pkg == null ? "(no automatic package)" : pkg.Replace(OdySee.Games.Pipelines.Geo11Setup.ToolsRoot, "…"))}");
                    Console.WriteLine($"      {target}");
                }
                return 0;
            }
            if (sub == "play" && a.Length > 2)
            {
                var g = lib.FirstOrDefault(x => x.Key.Equals(a[2], StringComparison.OrdinalIgnoreCase) || (x.Title ?? "").Equals(a[2], StringComparison.OrdinalIgnoreCase));
                if (g == null) { Console.Error.WriteLine("game not found: " + a[2]); return 2; }
                var prof = db.Find(g);
                var mode = a.Length > 3 && Enum.TryParse<OdySee.Games.Profiles.StereoModeType>(a[3].Replace("-", ""), true, out var t)
                    ? prof?.Modes.FirstOrDefault(m => m.Type == t) ?? new OdySee.Games.Profiles.StereoMode { Type = t }
                    : prof?.Modes.FirstOrDefault() ?? new OdySee.Games.Profiles.StereoMode { Type = OdySee.Games.Profiles.StereoModeType.ReshadeDepth, Shader = "Rendepth.fx" };
                var tools = System.Text.Json.JsonSerializer.Deserialize<OdySee.Games.Pipelines.ToolSettings>(
                    System.IO.File.Exists(ToolsFile) ? System.IO.File.ReadAllText(ToolsFile) : "{}") ?? new();
                using var disp = OdySee.Displays.DisplayDetector.Detect();
                var s = new OdySee.Games.GameSession(g, prof, mode, tools, disp, Console.WriteLine);
                var issues = s.Check();
                foreach (var i in issues) Console.WriteLine("check: " + i);
                if (a.Contains("--dry-run")) return issues.Count == 0 ? 0 : 3;
                s.RunAsync(ignoreWarnings: a.Contains("--force")).Wait();
                return 0;
            }
            if (sub == "import-samsung")
            {
                string src = a.Length > 2 ? a[2] : OdySee.Games.Profiles.SamsungGameInfoImporter.DefaultLocations.FirstOrDefault(System.IO.File.Exists);
                if (src == null) { Console.Error.WriteLine("GameInfo.json not found; pass its path"); return 2; }
                Console.WriteLine(OdySee.Games.Profiles.SamsungGameInfoImporter.ImportTo(src, UserProfilesDir()) + " profiles imported to " + UserProfilesDir() + @"\samsung");
                return 0;
            }
            if (sub == "recover" && a.Length > 2)
            {
                // games recover <gameKey>: only that game's open journal (others may belong to a running session)
                foreach (var j in OdySee.Games.Pipelines.InstallJournal.FindOpen().Where(j => string.Equals(j.GameKey, a[2], StringComparison.OrdinalIgnoreCase)))
                {
                    var problems = j.Restore();
                    Console.WriteLine(problems.Count == 0 ? "restored " + j.GameKey : "partial: " + string.Join("; ", problems));
                }
                return 0;
            }
            if (sub == "recover") { var r = OdySee.Games.GameSession.RecoverCrashedSessions(Console.WriteLine); Console.WriteLine(r.Count + " journals restored"); return 0; }
            Console.WriteLine("games scan | games play <key|title> [geo11|reshade-depth|samsung-hub] [--dry-run] [--force] | games recover");
            return 0;
        }

        private static string ToolsFile => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OdySee", "tools.json");

        private static int BusDump(string[] a)
        {
            foreach (var bus in new[] { "RHub2LFD", "LFD2RHub", "TransHub" })
            {
                if (!BusRegistry.Exists(bus)) { Console.WriteLine(bus + ": absent"); continue; }
                using var r = BusRegistry.OpenOrCreate(bus);
                Console.WriteLine($"{bus}: attach={r.AttachCount} nodes=[{string.Join(", ", r.Nodes)}]");
            }
            foreach (var n in new[] { "RHub", "LFD", "Device", "TransHub" }.Concat(a.Skip(1)))
            {
                if (!BusRegistry.Exists(n) && !QueueExists(n)) { Console.WriteLine("  queue " + n + ": absent"); continue; }
                using var q = NodeQueue.OpenOrCreate(n);
                Console.WriteLine($"  queue {n}: count={q.Count}");
            }
            return 0;
        }

        private static bool QueueExists(string node)
        {
            var h = OpenFileMapping(0xF001F, false, @"Local\p2pSharedMemory_" + node);
            if (h == IntPtr.Zero) return false;
            CloseHandle(h); return true;
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Ansi, EntryPoint = "OpenFileMappingA")]
        private static extern IntPtr OpenFileMapping(uint a, bool i, string n);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

        private static void WaitForCtrlC()
        {
            var done = new ManualResetEventSlim();
            Console.CancelKeyPress += (s, e) => { e.Cancel = true; done.Set(); };
            done.Wait();
        }
    }
}

