using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace OdySee.Diagnostics
{
    /// <summary>
    /// mtkDeviceProxy.exe mirrors every log line and bus message as a UDP datagram to 127.0.0.1:9001.
    /// This listener turns that into a live trace with no hooking or injection.
    /// </summary>
    public sealed class UdpTraceListener : IDisposable
    {
        private readonly UdpClient _udp;
        private readonly Thread _t;
        private volatile bool _stop;

        public event Action<DateTime, string> Line;

        public UdpTraceListener(int port = 9001)
        {
            _udp = new UdpClient();
            _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, port));
            _t = new Thread(Loop) { IsBackground = true, Name = "OdySee.UdpTrace" };
            _t.Start();
        }

        private void Loop()
        {
            var ep = new IPEndPoint(IPAddress.Any, 0);
            while (!_stop)
            {
                try
                {
                    var data = _udp.Receive(ref ep);
                    Line?.Invoke(DateTime.Now, Encoding.ASCII.GetString(data).TrimEnd('\0', '\r', '\n'));
                }
                catch (SocketException) { if (_stop) break; }
                catch (ObjectDisposedException) { break; }
            }
        }

        public void Dispose() { _stop = true; _udp.Close(); }
    }
}
