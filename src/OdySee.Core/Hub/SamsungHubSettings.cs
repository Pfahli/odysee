using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using OdySee.Proxy;

namespace OdySee.Hub
{
    /// <summary>
    /// Samsung Odyssey 3D Hub settings (%USERPROFILE%\AppData\LocalLow\Samsung\Odyssey3DHubUI\SettingsData\SettingsInfo.json).
    /// The official UI reads this file at start and pushes it to its service (OH/4/11); the service pipe is normally held
    /// by that UI, so OdySee changes the file and restarts the UI (the launcher also restarts the service).
    /// <para>The defaults OdySee wants (docs/re/02): no automatic full-screen video detection (IsConvertVideoTo3D = 0; it
    /// switched YouTube, games and OdySee's own full-screen windows into Samsung's converter), no silent auto convert, and
    /// "Standard" instead of "Split (SBS)" video type (otherwise every video is treated as side by side).</para>
    /// </summary>
    public static class SamsungHubSettings
    {
        public static string FilePath => Path.Combine(HubInstallation.UserDataDir, "SettingsData", "SettingsInfo.json");

        /// <summary>The values OdySee sets when it manages the official Hub.</summary>
        public static readonly IReadOnlyDictionary<string, int> OdySeeDefaults = new Dictionary<string, int>
        {
            ["IsConvertVideoTo3D"] = 0, // full-screen video detection off
            ["IsAutoConvert"] = 0,      // never convert without asking
            ["IsStandardVideo"] = 1,    // videos are 2D unless the user says otherwise
        };

        public static bool Exists => File.Exists(FilePath);

        /// <summary>Current integer settings (only numeric keys), or an empty map if the file is missing.</summary>
        public static Dictionary<string, int> Read()
        {
            var r = new Dictionary<string, int>();
            if (!Exists) return r;
            var st = JsonNode.Parse(File.ReadAllText(FilePath))?["Settings"]?.AsObject();
            if (st == null) return r;
            foreach (var kv in st)
                if (kv.Value is JsonValue v && v.GetValueKind() == JsonValueKind.Number) r[kv.Key] = v.GetValue<int>();
            return r;
        }

        /// <summary>Keys whose value differs from <paramref name="wanted"/>.</summary>
        public static List<string> Differences(IReadOnlyDictionary<string, int> wanted)
        {
            var cur = Read();
            return wanted.Where(w => !cur.TryGetValue(w.Key, out var v) || v != w.Value).Select(w => w.Key).ToList();
        }

        /// <summary>Writes the values into the file (backup SettingsInfo.json.odysee-bak the first time). Returns the changed keys.</summary>
        public static List<string> Write(IReadOnlyDictionary<string, int> wanted)
        {
            var changed = new List<string>();
            if (!Exists) return changed;
            var root = JsonNode.Parse(File.ReadAllText(FilePath));
            var st = root?["Settings"]?.AsObject();
            if (st == null) return changed;
            foreach (var w in wanted)
            {
                if (st[w.Key] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.GetValue<int>() == w.Value) continue;
                st[w.Key] = w.Value; changed.Add(w.Key);
            }
            if (changed.Count == 0) return changed;
            string bak = FilePath + ".odysee-bak";
            try { if (!File.Exists(bak)) File.Copy(FilePath, bak); } catch (IOException) { }
            File.WriteAllText(FilePath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })); // keep "Ctrl+Shift+1" as written by Samsung
            return changed;
        }

        /// <summary>
        /// Restarts the official Hub so it reads the file. Its launcher requires administrator rights (Windows asks the user;
        /// the UI cannot be started on its own and the service pipe only accepts elevated clients). The UI is killed after the
        /// launcher was accepted, not closed, so it cannot write its old values back. Returns null on success, else the reason.
        /// </summary>
        public static string RestartOfficialHub()
        {
            var dir = HubInstallation.HubDir;
            var launcher = dir == null ? null : Path.Combine(dir, "Odyssey3DHubLauncher.exe");
            if (launcher == null || !File.Exists(launcher)) return "Samsung's Odyssey 3D Hub is not installed";
            Process started;
            try { started = Process.Start(new ProcessStartInfo(launcher) { UseShellExecute = true, Verb = "runas", WorkingDirectory = dir }); }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return "administrator prompt declined"; }
            catch (Exception ex) { return ex.Message; }
            foreach (var p in Process.GetProcessesByName("Odyssey3DHubUI")) { try { p.Kill(); p.WaitForExit(3000); } catch { } }
            return started == null ? "launcher did not start" : null;
        }

        /// <summary>
        /// Writes <see cref="OdySeeDefaults"/> into the settings file (no administrator rights needed). The running Hub picks
        /// them up at its next start; <see cref="RestartOfficialHub"/> applies them at once.
        /// </summary>
        public static List<string> EnsureOdySeeDefaults() => Write(OdySeeDefaults);
    }
}
