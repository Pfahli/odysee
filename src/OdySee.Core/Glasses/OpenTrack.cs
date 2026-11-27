using System;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Threading;

namespace OdySee.Glasses
{
    /// <summary>
    /// OpenTrack "UDP over network" input: 48-byte packets of six little-endian doubles
    /// {x, y, z (cm), yaw, pitch, roll (degrees)} on port 4242. The de-facto exchange format for head tracking:
    /// OpenTrack itself (webcam face tracking, phones, IR clips), AITrack, and the Windows tools for AR glasses
    /// (XREAL, RayNeo, VITURE, Rokid IMU bridges) can all send it. 6DoF when the sender provides position.
    /// </summary>
    public sealed class OpenTrackReceiver : IHeadPoseSource
    {
        public const int DefaultPort = 4242;
        private readonly UdpClient _udp;
        private readonly Thread _thread;
        private volatile bool _stop;
        private HeadPose _cur = HeadPose.None;
        private Quaternion _rest = Quaternion.Identity; private Vector3 _restPos;
        private Quaternion _raw = Quaternion.Identity; private Vector3 _rawPos;
        private long _packets;

        public string Name => "OpenTrack UDP";
        public bool IsAvailable => _udp != null;
        public string Status { get; private set; }
        public int Dof => 6;
        public int Port { get; }
        public long Packets => Interlocked.Read(ref _packets);
        public HeadPose Current => _cur;

        public OpenTrackReceiver(int port = DefaultPort)
        {
            Port = port;
            try
            {
                _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
                _udp.Client.ReceiveTimeout = 250;
                Status = $"listening on 127.0.0.1:{port} (OpenTrack output: \"UDP over network\")";
                _thread = new Thread(Loop) { IsBackground = true, Name = "OpenTrack UDP" };
                _thread.Start();
            }
            catch (Exception ex) { Status = "UDP port " + port + ": " + ex.Message; }
        }

        private void Loop()
        {
            var ep = new IPEndPoint(IPAddress.Any, 0);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!_stop)
            {
                byte[] b;
                try { b = _udp.Receive(ref ep); }
                catch (SocketException) { continue; }
                catch (ObjectDisposedException) { break; }
                if (b.Length < 48) continue;
                double x = BitConverter.ToDouble(b, 0), y = BitConverter.ToDouble(b, 8), z = BitConverter.ToDouble(b, 16);
                double yaw = BitConverter.ToDouble(b, 24), pitch = BitConverter.ToDouble(b, 32), roll = BitConverter.ToDouble(b, 40);
                Apply(x, y, z, yaw, pitch, roll, sw.Elapsed.TotalSeconds);
                Interlocked.Increment(ref _packets);
                Status = "receiving";
            }
        }

        /// <summary>Converts an OpenTrack pose (cm, degrees; yaw left positive, pitch up positive) to RUB and stores it.</summary>
        public void Apply(double xCm, double yCm, double zCm, double yawDeg, double pitchDeg, double rollDeg, double t)
        {
            const double D = Math.PI / 180;
            _raw = Quaternion.CreateFromYawPitchRoll((float)(yawDeg * D), (float)(pitchDeg * D), (float)(rollDeg * D));
            _rawPos = new Vector3((float)(xCm * 10), (float)(yCm * 10), (float)(zCm * 10));
            _cur = new HeadPose(Quaternion.Normalize(Quaternion.Conjugate(_rest) * _raw), true, _rawPos - _restPos, true, t);
        }

        public void Recenter()
        {
            _rest = _raw; _restPos = _rawPos;
            var c = _cur;
            if (c.HasOrientation || c.HasPosition) _cur = new HeadPose(Quaternion.Identity, c.HasOrientation, Vector3.Zero, c.HasPosition, c.Time); // takes effect immediately
        }

        public void Dispose() { _stop = true; try { _udp?.Dispose(); } catch { } _thread?.Join(500); }

        /// <summary>Builds an OpenTrack packet (for tests and for forwarding our own tracking to other apps).</summary>
        public static byte[] Packet(double x, double y, double z, double yaw, double pitch, double roll)
        {
            var b = new byte[48];
            BitConverter.GetBytes(x).CopyTo(b, 0); BitConverter.GetBytes(y).CopyTo(b, 8); BitConverter.GetBytes(z).CopyTo(b, 16);
            BitConverter.GetBytes(yaw).CopyTo(b, 24); BitConverter.GetBytes(pitch).CopyTo(b, 32); BitConverter.GetBytes(roll).CopyTo(b, 40);
            return b;
        }
    }

    /// <summary>Simulated 3DoF head for testing without glasses: the mouse position over the primary screen = yaw / pitch.</summary>
    public sealed class MouseHeadPose : IHeadPoseSource
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        public string Name => "Simulated (mouse = head turn)";
        public bool IsAvailable => true;
        public string Status => "mouse over the primary screen: ±40° yaw, ±25° pitch";
        public int Dof => 3;
        private Quaternion _rest = Quaternion.Identity;
        private Quaternion Raw
        {
            get
            {
                if (!GetCursorPos(out var p)) return Quaternion.Identity;
                double w = Math.Max(1, GetSystemMetrics(0)), h = Math.Max(1, GetSystemMetrics(1));
                float yaw = (float)((0.5 - p.X / w) * 80 * Math.PI / 180), pitch = (float)((0.5 - p.Y / h) * 50 * Math.PI / 180);
                return Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0);
            }
        }
        public HeadPose Current => new HeadPose(Quaternion.Normalize(Quaternion.Conjugate(_rest) * Raw), true, Vector3.Zero, false, Environment.TickCount64 / 1000.0);
        public void Recenter() => _rest = Raw;
        public void Dispose() { }
    }
}
