using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace OdySee.HubApp
{
    /// <summary>Global hotkey (RegisterHotKey) and foreground-window tracking (SetWinEventHook), like the official Service.</summary>
    internal sealed class Win32Hooks : IDisposable
    {
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr h);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObj, int idChild, uint thread, uint time);

        private const int WM_HOTKEY = 0x0312, HOTKEY_ID = 0x0D3D;
        private const uint EVENT_SYSTEM_FOREGROUND = 3, WINEVENT_OUTOFCONTEXT = 0;
        private const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;

        private HwndSource _src;
        private IntPtr _hook;
        private readonly WinEventProc _proc;

        public event Action HotkeyPressed;
        public event Action<string> ForegroundProcessChanged;

        public Win32Hooks() { _proc = OnWinEvent; }

        public void Attach(IntPtr hwnd)
        {
            _src = HwndSource.FromHwnd(hwnd);
            _src.AddHook(WndProc);
            _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT);
        }

        public const int HotkeyBrightnessUp = 0x0B01, HotkeyBrightnessDown = 0x0B02;
        /// <summary>Raised for every registered hotkey id other than the 3D toggle.</summary>
        public event Action<int> HotkeyIdPressed;

        /// <summary>Parses "Ctrl+Alt+D" style text and registers it as the 3D toggle. Returns false if taken or invalid.</summary>
        public bool SetHotkey(string text) => SetHotkey(HOTKEY_ID, text, allowRepeat: false);

        /// <summary>Registers <paramref name="text"/> under <paramref name="id"/> (empty text = unregister).</summary>
        public bool SetHotkey(int id, string text, bool allowRepeat)
        {
            if (_src == null) return false;
            UnregisterHotKey(_src.Handle, id);
            if (string.IsNullOrWhiteSpace(text)) return true;
            uint mods = allowRepeat ? 0u : MOD_NOREPEAT; Key key = Key.None;
            foreach (var part in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                switch (part.ToLowerInvariant())
                {
                    case "ctrl": case "control": mods |= MOD_CONTROL; break;
                    case "alt": mods |= MOD_ALT; break;
                    case "shift": mods |= MOD_SHIFT; break;
                    case "win": mods |= MOD_WIN; break;
                    default: if (!Enum.TryParse(part, true, out key)) { if (part.Length == 1 && char.IsDigit(part[0])) key = Key.D0 + (part[0] - '0'); else return false; } break;
                }
            }
            if (key == Key.None) return false;
            return RegisterHotKey(_src.Handle, id, mods, (uint)KeyInterop.VirtualKeyFromKey(key));
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == WM_HOTKEY)
            {
                int id = w.ToInt32();
                if (id == HOTKEY_ID) HotkeyPressed?.Invoke(); else HotkeyIdPressed?.Invoke(id);
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObj, int idChild, uint thread, uint time)
        {
            try
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                using var p = Process.GetProcessById((int)pid);
                ForegroundProcessChanged?.Invoke(p.ProcessName);
            }
            catch { }
        }

        public static string CurrentForegroundProcess()
        {
            try { GetWindowThreadProcessId(GetForegroundWindow(), out uint pid); using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
            catch { return null; }
        }

        public void Dispose()
        {
            if (_src != null)
            {
                foreach (var id in new[] { HOTKEY_ID, HotkeyBrightnessUp, HotkeyBrightnessDown }) UnregisterHotKey(_src.Handle, id);
                _src.RemoveHook(WndProc);
            }
            if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        }
    }
}
