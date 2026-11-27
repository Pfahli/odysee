using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OdySee.Ddc;

namespace OdySee.Displays
{
    /// <summary>Something whose brightness can be read and set in percent (0–100).</summary>
    public interface IBrightnessTarget : IDisposable
    {
        string Id { get; }
        string Name { get; }
        /// <summary>"DDC/CI" (external monitors) or "Windows" (internal panels via WMI).</summary>
        string Kind { get; }
        int? GetPercent();
        bool SetPercent(int percent);
    }

    /// <summary>External monitor brightness via DDC/CI VCP 0x10, the same channel Windows 11 uses for external monitors.</summary>
    public sealed class DdcBrightnessTarget : IBrightnessTarget
    {
        public DdcMonitor Monitor { get; }
        public MonitorIdentity Identity { get; }
        private uint _max = 100;
        private readonly object _io = new object(); // DDC is slow and not re-entrant

        public DdcBrightnessTarget(DdcMonitor m, MonitorIdentity id) { Monitor = m; Identity = id; }
        public string Id => "ddc:" + Monitor.DeviceName + ":" + Monitor.Index;
        public string Name => (Identity?.FriendlyName ?? Monitor.Description) + " (" + Monitor.DeviceName.Replace(@"\\.\", "") + ")";
        public string Kind => "DDC/CI";
        public bool IsSamsung => Identity?.ManufacturerId == "SAM";

        public int? GetPercent()
        {
            lock (_io)
            {
                if (!Monitor.TryGet(Vcp.Brightness, out var v) || v.Maximum == 0) return null;
                _max = v.Maximum;
                return (int)Math.Round(v.Current * 100.0 / v.Maximum);
            }
        }

        public bool SetPercent(int percent)
        {
            percent = Math.Max(0, Math.Min(100, percent));
            lock (_io)
            {
                try { Monitor.Set(Vcp.Brightness, (uint)Math.Round(percent * _max / 100.0)); return true; }
                catch { return false; }
            }
        }

        public void Dispose() => Monitor.Dispose();
    }

    /// <summary>
    /// Internal panel brightness through Windows' own brightness API (WMI root\wmi WmiMonitorBrightness[Methods]),
    /// i.e. what the Windows quick-settings slider and laptop Fn keys change. Late-bound COM, so no extra package.
    /// </summary>
    public sealed class WindowsBrightnessTarget : IBrightnessTarget
    {
        public string Id => "wmi:internal";
        public string Name => "Built-in display (Windows brightness)";
        public string Kind => "Windows";

        private static object Wmi()
        {
            var t = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (t == null) return null;
            dynamic loc = Activator.CreateInstance(t);
            return loc.ConnectServer(".", @"root\wmi");
        }

        public static bool IsAvailable()
        {
            try { return new WindowsBrightnessTarget().GetPercent().HasValue; } catch { return false; }
        }

        public int? GetPercent()
        {
            try
            {
                dynamic svc = Wmi(); if (svc == null) return null;
                foreach (dynamic o in svc.ExecQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE"))
                    return (int)(byte)o.CurrentBrightness;
            }
            catch { }
            return null;
        }

        public bool SetPercent(int percent)
        {
            percent = Math.Max(0, Math.Min(100, percent));
            try
            {
                dynamic svc = Wmi(); if (svc == null) return false;
                bool any = false;
                foreach (dynamic o in svc.ExecQuery("SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE"))
                {
                    o.WmiSetBrightness(1, (byte)percent); any = true;
                }
                return any;
            }
            catch { return false; }
        }

        public void Dispose() { }
    }

    /// <summary>
    /// One brightness control for the hub: picks targets, coalesces fast slider changes into few (slow) DDC writes,
    /// and polls so changes made elsewhere (Windows Settings, monitor OSD, other tools) show up in OdySee.
    /// </summary>
    public sealed class BrightnessService : IDisposable
    {
        private readonly List<IBrightnessTarget> _targets = new List<IBrightnessTarget>();
        private readonly Timer _poll;
        private readonly Thread _writer;
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private volatile bool _stop;
        private int _pending = -1;
        private int? _last;
        private DateTime _lastWrite = DateTime.MinValue;

        public IReadOnlyList<IBrightnessTarget> Targets => _targets;
        public IBrightnessTarget Current { get; private set; }
        public int? Percent => _last;
        /// <summary>Raised (on a worker thread) when the brightness changed: by us or externally.</summary>
        public event Action<int, bool> Changed; // (percent, external)

        public BrightnessService(int pollMs = 3000)
        {
            Refresh();
            _writer = new Thread(WriteLoop) { IsBackground = true, Name = "OdySee.Brightness" };
            _writer.Start();
            _poll = new Timer(_ => Poll(), null, 500, pollMs);
        }

        /// <summary>Re-enumerates targets. The Samsung DDC monitor (the Odyssey) is preferred, then any DDC monitor, then the internal panel.</summary>
        public void Refresh(string preferId = null)
        {
            foreach (var t in _targets) t.Dispose();
            _targets.Clear();
            var ids = MonitorIdentity.Enumerate();
            foreach (var m in DdcMonitor.Enumerate())
            {
                var id = ids.FirstOrDefault(x => string.Equals(x.AdapterDevice, m.DeviceName, StringComparison.OrdinalIgnoreCase));
                var t = new DdcBrightnessTarget(m, id);
                if (t.GetPercent().HasValue) _targets.Add(t); else t.Dispose();
            }
            if (WindowsBrightnessTarget.IsAvailable()) _targets.Add(new WindowsBrightnessTarget());
            Current = _targets.FirstOrDefault(t => t.Id == preferId)
                   ?? _targets.OfType<DdcBrightnessTarget>().FirstOrDefault(t => t.IsSamsung)
                   ?? _targets.FirstOrDefault();
            _last = null;
        }

        public void Select(string id) { Current = _targets.FirstOrDefault(t => t.Id == id) ?? Current; _last = null; Poll(); }

        /// <summary>Requests a brightness; returns immediately, writes are coalesced on a worker thread.</summary>
        public void Set(int percent)
        {
            percent = Math.Max(0, Math.Min(100, percent));
            Interlocked.Exchange(ref _pending, percent);
            _last = percent;
            _wake.Set();
        }

        public int Step(int delta)
        {
            int baseVal = _pending >= 0 ? _pending : (_last ?? Current?.GetPercent() ?? 50);
            int v = Math.Max(0, Math.Min(100, baseVal + delta));
            Set(v);
            return v;
        }

        private void WriteLoop()
        {
            while (!_stop)
            {
                _wake.WaitOne(500);
                int v = Interlocked.Exchange(ref _pending, -1);
                if (v < 0 || Current == null) continue;
                if (Current.SetPercent(v)) { _lastWrite = DateTime.UtcNow; try { Changed?.Invoke(v, false); } catch { } }
                Thread.Sleep(60); // DDC/CI needs ~50 ms between commands
            }
        }

        private void Poll()
        {
            if (_stop || Current == null || _pending >= 0) return;
            if ((DateTime.UtcNow - _lastWrite).TotalSeconds < 2) return; // don't fight our own writes
            var v = Current.GetPercent();
            if (v == null) return;
            bool external = _last.HasValue && v != _last;
            bool first = !_last.HasValue;
            _last = v;
            if (external || first) { try { Changed?.Invoke(v.Value, external); } catch { } }
        }

        public void Dispose()
        {
            _stop = true; _wake.Set();
            _poll.Dispose();
            foreach (var t in _targets) t.Dispose();
        }
    }
}
