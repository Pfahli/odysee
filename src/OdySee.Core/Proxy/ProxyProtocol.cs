using System;
using System.Globalization;

namespace OdySee.Proxy
{
    /// <summary>Wire vocabulary of mtkDeviceProxy.exe (Odyssey 3D Hub 1.6.1). See docs/re/01-device-protocol.md §4.</summary>
    public static class ProxyProtocol
    {
        public const string Bus = "RHub2LFD";
        /// <summary>Node the proxy reads commands from.</summary>
        public const string ProxyNode = "LFD";
        /// <summary>Node the official Hub (txBridge) reads from. Do not consume it while the Hub runs.</summary>
        public const string HubNode = "RHub";
        public const string DebugUdpHost = "127.0.0.1";
        public const int DebugUdpPort = 9001;

        // PC -> monitor / proxy
        public static string Set3dFlag(bool on) => "PC2MON:CMD:Set3dFlag " + (on ? "1" : "0");
        public const string Get3dFlag = "PC2MON:CMD:Get3dFlag";
        public const string GetCurrentSource = "PC2MON:CMD:GetCurrentSource";
        public const string WakeupWdt = "PC2MON:CMD:wakeupWDT";
        public static string WakeupWatchdog(int timeoutMs, int mode) =>
            "PC2MON:CMD:wakeupWatchdog " + timeoutMs.ToString(CultureInfo.InvariantCulture) + " " + mode.ToString(CultureInfo.InvariantCulture);
        public const string CheckDevice = "DLL2DEVPROXY:CMD:CheckDevice";
        public const string CheckDeviceProxy = "DLL2DEVPROXY:CMD:CheckDeviceProxy";
        public static string SimUpdateWdTime(int ms) => "MONITORSIM2MTK:CMD:UpdateWDTime " + ms.ToString(CultureInfo.InvariantCulture);

        // monitor / proxy -> PC
        public const string Resp3dFlag = "MON2PC:RESPONSE:3D_Flag ";
        public const string NotiPip = "MON2PC:NOTI:Pip_Changed ";
        public const string NotiPivot = "MON2PC:NOTI:Pivot_Changed ";
        public const string NotiSource3D = "MON2PC:NOTI:CableConnectionState_Changed ";
        public const string NotiFwUpdate = "MON2PC:NOTI:FW_Update ";
        public const string NotiSource = "MON2PC:NOTI:SRC_Changed ";
        public const string NotiPowerOn = "MON2PC:NOTI:PowerOn_Flag ";
        public const string StatPowerOn = "PROXY2DLL:STAT:Power ON";
        public const string StatPowerOff = "PROXY2DLL:STAT:Power OFF";
        public const string RespDeviceReady = "DEVPROXY2DLL:RESPONSE:DEVICE READY";
        public const string RespDeviceNoResponse = "DEVPROXY2DLL:RESPONSE:DEVICE NO RESPONSE";
        public const string RespProxyReady = "DEVPROXY2DLL:RESPONSE:PROXY READY";
    }

    public enum ProxyEventKind
    {
        Unknown, ThreeD, Pip, Pivot, Source3DCapable, FirmwareUpdatePending, SourceChanged, PowerFlag,
        PowerOn, PowerOff, DeviceReady, DeviceNoResponse, ProxyReady, ProxyLog
    }

    /// <summary>One parsed message coming back from the proxy.</summary>
    public sealed class ProxyEvent
    {
        public ProxyEventKind Kind { get; }
        public int? Value { get; }
        public string Text { get; }
        public string Raw { get; }
        public DateTime Timestamp { get; } = DateTime.Now;

        public ProxyEvent(ProxyEventKind kind, int? value, string text, string raw) { Kind = kind; Value = value; Text = text; Raw = raw; }

        public override string ToString() => Kind + (Value.HasValue ? "=" + Value.Value : "") + (Text != null ? " '" + Text + "'" : "");

        public static ProxyEvent Parse(string payload)
        {
            string p = (payload ?? "").Trim();
            int? Num(string prefix)
            {
                int v; return int.TryParse(p.Substring(prefix.Length).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : (int?)null;
            }
            if (p.StartsWith(ProxyProtocol.Resp3dFlag, StringComparison.Ordinal)) return new ProxyEvent(ProxyEventKind.ThreeD, Num(ProxyProtocol.Resp3dFlag), null, payload);
            if (p.StartsWith(ProxyProtocol.NotiPip, StringComparison.Ordinal)) return new ProxyEvent(ProxyEventKind.Pip, Num(ProxyProtocol.NotiPip), null, payload);
            if (p.StartsWith(ProxyProtocol.NotiPivot, StringComparison.Ordinal)) return new ProxyEvent(ProxyEventKind.Pivot, Num(ProxyProtocol.NotiPivot), null, payload);
            if (p.StartsWith(ProxyProtocol.NotiSource3D, StringComparison.Ordinal)) return new ProxyEvent(ProxyEventKind.Source3DCapable, Num(ProxyProtocol.NotiSource3D), null, payload);
            if (p.StartsWith(ProxyProtocol.NotiFwUpdate, StringComparison.Ordinal)) return new ProxyEvent(ProxyEventKind.FirmwareUpdatePending, Num(ProxyProtocol.NotiFwUpdate), null, payload);
            if (p.StartsWith(ProxyProtocol.NotiSource, StringComparison.Ordinal)) return new ProxyEvent(ProxyEventKind.SourceChanged, null, p.Substring(ProxyProtocol.NotiSource.Length), payload);
            if (p.StartsWith(ProxyProtocol.NotiPowerOn, StringComparison.Ordinal)) return new ProxyEvent(ProxyEventKind.PowerFlag, Num(ProxyProtocol.NotiPowerOn), null, payload);
            if (p == ProxyProtocol.StatPowerOn) return new ProxyEvent(ProxyEventKind.PowerOn, 1, null, payload);
            if (p == ProxyProtocol.StatPowerOff) return new ProxyEvent(ProxyEventKind.PowerOff, 0, null, payload);
            if (p == ProxyProtocol.RespDeviceReady) return new ProxyEvent(ProxyEventKind.DeviceReady, 1, null, payload);
            if (p == ProxyProtocol.RespDeviceNoResponse) return new ProxyEvent(ProxyEventKind.DeviceNoResponse, 0, null, payload);
            if (p == ProxyProtocol.RespProxyReady) return new ProxyEvent(ProxyEventKind.ProxyReady, 1, null, payload);
            if (p.StartsWith("###", StringComparison.Ordinal)) return new ProxyEvent(ProxyEventKind.ProxyLog, null, p, payload);
            return new ProxyEvent(ProxyEventKind.Unknown, null, p, payload);
        }
    }

    /// <summary>Last known monitor state as reported by the proxy. Null = not reported yet.</summary>
    public sealed class MonitorState
    {
        public bool? UsbPresent;          // "power" as the Hub sees it: MTK USB function enumerated
        public bool? DeviceResponding;
        public bool? ProxyResponding;
        public bool? ThreeD;              // lens / 3D flag
        public bool? Pip;
        public bool? Pivot;
        public bool? Source3DCapable;     // a.k.a. "CableConnectionState" / getVideoCablePluggedFlag
        public bool? FirmwareUpdatePending;
        public string Source;
        public DateTime LastMessage;

        public MonitorState Clone() => (MonitorState)MemberwiseClone();

        public void Apply(ProxyEvent e)
        {
            LastMessage = e.Timestamp;
            bool? b = e.Value.HasValue ? e.Value.Value != 0 : (bool?)null;
            switch (e.Kind)
            {
                case ProxyEventKind.ThreeD: ThreeD = b; DeviceResponding = true; break;
                case ProxyEventKind.Pip: Pip = b; break;
                case ProxyEventKind.Pivot: Pivot = b; break;
                case ProxyEventKind.Source3DCapable: Source3DCapable = b; break;
                case ProxyEventKind.FirmwareUpdatePending: FirmwareUpdatePending = b; break;
                case ProxyEventKind.SourceChanged: Source = e.Text; break;
                case ProxyEventKind.PowerFlag: UsbPresent = b; break;
                case ProxyEventKind.PowerOn: UsbPresent = true; break;
                case ProxyEventKind.PowerOff: UsbPresent = false; DeviceResponding = false; break;
                case ProxyEventKind.DeviceReady: DeviceResponding = true; ProxyResponding = true; break;
                case ProxyEventKind.DeviceNoResponse: DeviceResponding = false; ProxyResponding = true; break;
                case ProxyEventKind.ProxyReady: ProxyResponding = true; break;
            }
        }

        public override string ToString()
        {
            string F(bool? v) => v.HasValue ? (v.Value ? "on" : "off") : "?";
            return "usb=" + F(UsbPresent) + " device=" + F(DeviceResponding) + " proxy=" + F(ProxyResponding) +
                   " 3D=" + F(ThreeD) + " pip=" + F(Pip) + " pivot=" + F(Pivot) + " src3D=" + F(Source3DCapable) +
                   " fwPending=" + F(FirmwareUpdatePending) + (Source != null ? " src=" + Source : "");
        }
    }
}
