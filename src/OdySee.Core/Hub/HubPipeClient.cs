using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace OdySee.Hub
{
    /// <summary>Settings record the Unity UI sends to the service (docs/re/03 §4.1). Field order matters.</summary>
    public sealed class HubSettings
    {
        public string OverlayKey = "Ctrl+Shift+1", ThreeDModeKey = "Ctrl+Shift+2",
                      DepthMinusKey = "Ctrl+Shift+3", DepthPlusKey = "Ctrl+Shift+4",
                      PopoutMinusKey = "Ctrl+Shift+5", PopoutPlusKey = "Ctrl+Shift+6";
        public string Language = "en-US";
        public int CursorType = 0;
        public bool ConvertVideoTo3D = true, AutoGameScan = true, AutoRun = true, AutoConvert = false, StandardVideo = true;

        /// <summary><c>OH/4/11/&lt;6 keys&gt;/&lt;Language&gt;/&lt;CursorType&gt;/&lt;IsConvertVideoTo3D&gt;/&lt;IsAutoGameScan&gt;/&lt;IsAutoRun&gt;/&lt;IsAutoConvert&gt;/&lt;IsStandardVideo&gt;</c></summary>
        public string ToPayload()
        {
            string B(bool b) => b ? "1" : "0";
            return string.Join("/", OverlayKey, ThreeDModeKey, DepthMinusKey, DepthPlusKey, PopoutMinusKey, PopoutPlusKey,
                Language, CursorType.ToString(), B(ConvertVideoTo3D), B(AutoGameScan), B(AutoRun), B(AutoConvert), B(StandardVideo));
        }
    }

    /// <summary>
    /// Client for the official Odyssey3DHubService named pipe <c>\\.\pipe\Odyssey3DHubPipe</c>
    /// (line-based UTF-8, frames <c>OH/&lt;cmd&gt;/&lt;sub&gt;/&lt;payload&gt;</c>, see docs/re/03 §6.1 and docs/re/02).
    /// The Unity UI is the normal client; only one client can connect at a time, so close the UI first.
    /// </summary>
    public sealed class HubPipeClient : IDisposable
    {
        public const string PipeName = "Odyssey3DHubPipe";
        private readonly NamedPipeClientStream _pipe;
        private readonly StreamWriter _w;
        private readonly StreamReader _r;
        private readonly Thread _t;
        private volatile bool _stop;

        /// <summary>Raw lines sent by the service (e.g. <c>OH/x/9/0</c> device status).</summary>
        public event Action<string> LineReceived;

        public HubPipeClient(int connectTimeoutMs = 2000)
        {
            _pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            _pipe.Connect(connectTimeoutMs);
            var enc = new UTF8Encoding(false);
            _w = new StreamWriter(_pipe, enc) { AutoFlush = true };
            _r = new StreamReader(_pipe, enc);
            _t = new Thread(() =>
            {
                try { string l; while (!_stop && (l = _r.ReadLine()) != null) LineReceived?.Invoke(l); } catch { }
            }) { IsBackground = true, Name = "OdySee.HubPipe" };
            _t.Start();
        }

        public void Send(int cmd, int sub, string payload = "") => _w.WriteLine("OH/" + cmd + "/" + sub + "/" + (payload ?? ""));

        public void RequestDeviceStatus() => Send(3, 8);
        public void UiReady() => Send(2, 5);
        public void ApplySettings(HubSettings s) => Send(4, 11, s.ToPayload());
        /// <summary>Launch a game through the service's 3D game launcher: <c>OH/1/1/Title/ExePath/Tier/Params</c>.</summary>
        public void LaunchGame(string title, string exePath, string tier = "Normal", IEnumerable<string> parameters = null)
            => Send(1, 1, title + "/" + exePath + "/" + tier + "/" + (parameters == null ? "" : string.Join(" ", parameters)));
        public void CancelLaunch() => Send(1, 2);

        public void Dispose() { _stop = true; try { _pipe.Dispose(); } catch { } }
    }
}
