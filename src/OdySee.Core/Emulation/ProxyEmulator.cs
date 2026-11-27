using System;
using System.Text;
using System.Threading;
using OdySee.Bus;
using OdySee.Proxy;

namespace OdySee.Emulation
{
    /// <summary>
    /// Software stand-in for mtkDeviceProxy.exe + monitor, following the behaviour recovered from
    /// FUN_00404420 / FUN_004022a0 (docs/re/01-device-protocol.md §4). Use it to develop and test
    /// against the bus without hardware: <c>odysee emulate</c>.
    /// </summary>
    public sealed class ProxyEmulator : IDisposable
    {
        private readonly BusNode _lfd;
        private readonly Thread _t;
        private volatile bool _stop;
        private int _id = 1;

        public bool UsbPresent = true, ThreeD, Pip, Pivot, Source3D = true, FwPending;
        public event Action<string> Log;

        public ProxyEmulator(string bus = ProxyProtocol.Bus)
        {
            _lfd = new BusNode(bus, ProxyProtocol.ProxyNode);
            _t = new Thread(Loop) { IsBackground = true, Name = "OdySee.ProxyEmulator" };
            _t.Start();
        }

        public void Send(string payload)
        {
            Log?.Invoke("LFD -> " + payload);
            _lfd.Broadcast(Framing.Encode(Interlocked.Increment(ref _id), payload));
        }

        /// <summary>Emits the snapshot the real proxy sends right after the monitor appears.</summary>
        public void AnnouncePowerOn()
        {
            UsbPresent = true;
            Send(ProxyProtocol.StatPowerOn);
            Send(ProxyProtocol.NotiPip + B(Pip));
            Send(ProxyProtocol.NotiPivot + B(Pivot));
            Send(ProxyProtocol.Resp3dFlag + B(ThreeD));
            Send(ProxyProtocol.NotiFwUpdate + B(FwPending));
            Send(ProxyProtocol.NotiSource3D + B(Source3D));
        }

        public void SimulatePivot(bool on) { Pivot = on; Send(ProxyProtocol.NotiPivot + B(on)); }
        public void SimulatePowerOff() { UsbPresent = false; Send(ProxyProtocol.StatPowerOff); }

        private static string B(bool b) => b ? "1" : "0";

        private void Loop()
        {
            while (!_stop)
            {
                byte[] m;
                try { m = _lfd.Inbox.Dequeue(200); } catch (OperationCanceledException) { break; }
                if (m == null) continue;
                foreach (var f in Framing.DecodeAll(Encoding.ASCII.GetString(m))) Handle(f.Payload);
            }
        }

        private void Handle(string p)
        {
            Log?.Invoke("LFD <- " + p);
            if (p.StartsWith("PC2MON:CMD:Set3dFlag ", StringComparison.Ordinal))
            {
                int v; if (!int.TryParse(p.Substring(21), out v) || (v != 0 && v != 1)) return; // proxy ignores other values
                if (!UsbPresent) return;                                                         // "Device not responding."
                ThreeD = v == 1; Send(ProxyProtocol.Resp3dFlag + B(ThreeD));
            }
            else if (p.StartsWith("PC2MON:CMD:wakeupWatchdog ", StringComparison.Ordinal))
            {
                var parts = p.Substring(27).Split(' ');
                int mode; if (parts.Length == 2 && int.TryParse(parts[1], out mode) && UsbPresent)
                { if (mode == 3 && !ThreeD) ThreeD = true; Send(ProxyProtocol.Resp3dFlag + B(ThreeD)); }
            }
            else if (p == ProxyProtocol.Get3dFlag) { if (UsbPresent) Send(ProxyProtocol.Resp3dFlag + B(ThreeD)); }
            else if (p == ProxyProtocol.CheckDevice) Send(UsbPresent ? ProxyProtocol.RespDeviceReady : ProxyProtocol.RespDeviceNoResponse);
            else if (p == ProxyProtocol.CheckDeviceProxy) Send(ProxyProtocol.RespProxyReady);
            // GetCurrentSource / wakeupWDT: the real proxy sends no reply.
        }

        public void Dispose()
        {
            _stop = true;
            try { _lfd.Inbox.SignalTerminate(); } catch { }
            _t.Join(1000);
            _lfd.Dispose();
        }
    }
}
