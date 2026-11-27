using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OdySee.Bus;

namespace OdySee.Proxy
{
    /// <summary>
    /// High-level client for mtkDeviceProxy.exe, a drop-in replacement for txBridge.dll written from the RE'd protocol.
    /// <para>
    /// It registers its own node (default <c>OdySee</c>) on bus <c>RHub2LFD</c>, so the proxy broadcasts every reply
    /// and notification to it as well. It never consumes the official Hub's <c>RHub</c> queue, so it can run next to
    /// the official Odyssey 3D Hub.
    /// </para>
    /// </summary>
    public sealed class ProxyClient : IDisposable
    {
        private readonly BusNode _node;
        private readonly Thread _reader;
        private volatile bool _stop;
        private int _nextId = 1000;
        private readonly object _gate = new object();
        private readonly MonitorState _state = new MonitorState();
        private Timer _keepAlive;

        /// <summary>Raised on the reader thread for every message the proxy broadcasts.</summary>
        public event Action<ProxyEvent> MessageReceived;
        /// <summary>Raised after <see cref="State"/> changed.</summary>
        public event Action<MonitorState> StateChanged;

        public string NodeName => _node.Name;
        public MonitorState State { get { lock (_gate) return _state.Clone(); } }

        public ProxyClient(string nodeName = "OdySee", string bus = ProxyProtocol.Bus)
        {
            if (nodeName == ProxyProtocol.ProxyNode || nodeName == ProxyProtocol.HubNode)
                throw new ArgumentException("Use your own node name: 'LFD' and 'RHub' belong to the proxy and the official Hub.");
            _node = new BusNode(bus, nodeName);
            _reader = new Thread(ReadLoop) { IsBackground = true, Name = "OdySee.ProxyClient" };
            _reader.Start();
        }

        /// <summary>True when an mtkDeviceProxy (or official Hub) has created the bus.</summary>
        public static bool BusExists(string bus = ProxyProtocol.Bus) => BusRegistry.Exists(bus);

        /// <summary>Sends a raw payload (framed) to the proxy's <c>LFD</c> queue.</summary>
        public void SendRaw(string payload)
        {
            int id = Interlocked.Increment(ref _nextId);
            BusNode.SendTo(ProxyProtocol.ProxyNode, Framing.Encode(id, payload));
        }

        public Task<ProxyEvent> RequestAsync(string payload, Func<ProxyEvent, bool> match, int timeoutMs = 1500, CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource<ProxyEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<ProxyEvent> h = null;
            h = e => { if (match(e)) tcs.TrySetResult(e); };
            MessageReceived += h;
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            cts.Token.Register(() => tcs.TrySetResult(null));
            SendRaw(payload);
            return tcs.Task.ContinueWith(t => { MessageReceived -= h; cts.Dispose(); return t.Result; }, TaskScheduler.Default);
        }

        /// <summary>Asks the proxy if the monitor's USB function answers. Null = proxy not answering.</summary>
        public async Task<bool?> CheckDeviceAsync(int timeoutMs = 1500)
        {
            var e = await RequestAsync(ProxyProtocol.CheckDevice,
                x => x.Kind == ProxyEventKind.DeviceReady || x.Kind == ProxyEventKind.DeviceNoResponse, timeoutMs).ConfigureAwait(false);
            return e == null ? (bool?)null : e.Kind == ProxyEventKind.DeviceReady;
        }

        public async Task<bool> CheckProxyAsync(int timeoutMs = 1500)
        {
            var e = await RequestAsync(ProxyProtocol.CheckDeviceProxy, x => x.Kind == ProxyEventKind.ProxyReady, timeoutMs).ConfigureAwait(false);
            return e != null;
        }

        public async Task<bool?> Get3DAsync(int timeoutMs = 1500)
        {
            var e = await RequestAsync(ProxyProtocol.Get3dFlag, x => x.Kind == ProxyEventKind.ThreeD, timeoutMs).ConfigureAwait(false);
            return e?.Value.HasValue == true ? e.Value.Value != 0 : (bool?)null;
        }

        /// <summary>Switches the panel's 3D (lens) mode. Returns the state the monitor confirmed, or null on timeout.</summary>
        public async Task<bool?> Set3DAsync(bool on, int timeoutMs = 3000)
        {
            var e = await RequestAsync(ProxyProtocol.Set3dFlag(on),
                x => x.Kind == ProxyEventKind.ThreeD && x.Value == (on ? 1 : 0), timeoutMs).ConfigureAwait(false);
            if (e == null) { var now = await Get3DAsync().ConfigureAwait(false); return now; }
            return on;
        }

        /// <summary>Arms or kicks the proxy watchdog (<c>PC2MON:CMD:wakeupWatchdog ms mode</c>). Mode 3 = keep 3D on (observed); 0/2 semantics unknown.</summary>
        public void KickWatchdog(int timeoutMs, int mode = 3) => SendRaw(ProxyProtocol.WakeupWatchdog(timeoutMs, mode));

        /// <summary>Re-arms the watchdog with the proxy's default timeout.</summary>
        public void WakeupWdt() => SendRaw(ProxyProtocol.WakeupWdt);

        /// <summary>Sends <see cref="KickWatchdog"/> every <paramref name="periodMs"/> (pass 0 to stop).</summary>
        public void SetKeepAlive(int periodMs, int watchdogMs = 5000, int mode = 3)
        {
            _keepAlive?.Dispose(); _keepAlive = null;
            if (periodMs > 0) _keepAlive = new Timer(_ => { try { KickWatchdog(watchdogMs, mode); } catch { } }, null, 0, periodMs);
        }

        private void ReadLoop()
        {
            var sb = new StringBuilder();
            while (!_stop)
            {
                byte[] msg;
                try { msg = _node.Inbox.Dequeue(250); }
                catch (OperationCanceledException) { if (_stop) break; _node.Inbox.ResetState(); continue; }
                catch (ObjectDisposedException) { break; }
                if (msg == null) continue;
                string text = Encoding.ASCII.GetString(msg);
                var frames = Framing.DecodeAll(text);
                if (frames.Count == 0) Dispatch(text.Trim('\0', ' '));
                else foreach (var f in frames) Dispatch(f.Payload);
            }
        }

        private void Dispatch(string payload)
        {
            if (string.IsNullOrEmpty(payload)) return;
            var e = ProxyEvent.Parse(payload);
            MonitorState snapshot;
            lock (_gate) { _state.Apply(e); snapshot = _state.Clone(); }
            try { MessageReceived?.Invoke(e); } catch { }
            try { StateChanged?.Invoke(snapshot); } catch { }
        }

        public void Dispose()
        {
            _stop = true;
            _keepAlive?.Dispose();
            try { _reader.Join(1000); } catch { }
            _node.Dispose();
        }
    }
}
