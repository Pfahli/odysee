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
            if (!Parse(text, out uint mods, out uint vk)) return false;
            return RegisterHotKey(_src.Handle, id, mods | (allowRepeat ? 0u : MOD_NOREPEAT), vk);
        }

        private static bool Parse(string text, out uint mods, out uint vk)
        {
            mods = 0; vk = 0; Key key = Key.None;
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
            vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            return true;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == WM_HOTKEY)
            {
                int id = w.ToInt32();
                if (id == HOTKEY_ID) HotkeyPressed?.Invoke(); else Fire(id);
                handled = true;
            }
            return IntPtr.Zero;
        }

        // ---------------------------------------------------------------- the same key through a low-level keyboard hook
        // Games that read the keyboard as Raw Input with RIDEV_NOHOTKEYS (GTA V) switch off every RegisterHotKey combination while
        // they have the focus: Ctrl+Alt+O never arrived. A low-level hook still sees the keys (nothing is swallowed); it runs only
        // while a game session is on.
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc fn, IntPtr mod, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
        private delegate IntPtr LowLevelProc(int code, IntPtr w, IntPtr l);
        private LowLevelProc _llProc;
        private IntPtr _llHook;
        private readonly Dictionary<int, (uint mods, uint vk)> _watched = new();
        private readonly Dictionary<int, long> _lastFired = new();

        /// <summary>Also watch <paramref name="text"/> (raised as <see cref="HotkeyIdPressed"/> with <paramref name="id"/>) while the keyboard hook is on.</summary>
        public void WatchKey(int id, string text)
        {
            _watched.Remove(id);
            if (!string.IsNullOrWhiteSpace(text) && Parse(text, out uint mods, out uint vk)) _watched[id] = (mods, vk);
        }

        /// <summary>The keyboard hook on (a game session runs) or off.</summary>
        public void SetKeyHook(bool on)
        {
            if (on && _llHook == IntPtr.Zero)
            {
                _llProc ??= LowLevel;
                _llHook = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, _llProc, GetModuleHandleW(null), 0);
                // the newest hook is asked first: a game (or its launcher) that hooks the keyboard after us and keeps the keys to
                // itself would hide Ctrl+Alt+O, so the hook is put back in front every few seconds while the session runs
                _rehook ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                _rehook.Tick -= Rehook; _rehook.Tick += Rehook; _rehook.Start();
            }
            else if (!on && _llHook != IntPtr.Zero) { _rehook?.Stop(); UnhookWindowsHookEx(_llHook); _llHook = IntPtr.Zero; }
        }

        private System.Windows.Threading.DispatcherTimer _rehook;
        private void Rehook(object sender, EventArgs e)
        {
            if (_llHook == IntPtr.Zero) return;
            var fresh = SetWindowsHookEx(13, _llProc, GetModuleHandleW(null), 0);
            if (fresh == IntPtr.Zero) return;
            UnhookWindowsHookEx(_llHook); _llHook = fresh;
        }

        private IntPtr LowLevel(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0 && (w == (IntPtr)0x100 || w == (IntPtr)0x104))   // WM_KEYDOWN, WM_SYSKEYDOWN
            {
                uint vk = (uint)Marshal.ReadInt32(l);
                foreach (var (id, k) in _watched)
                {
                    if (k.vk != vk) continue;
                    bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
                    uint mods = (Down(0x11) ? MOD_CONTROL : 0) | (Down(0x12) ? MOD_ALT : 0) | (Down(0x10) ? MOD_SHIFT : 0) | (Down(0x5B) || Down(0x5C) ? MOD_WIN : 0);
                    if (mods == k.mods) { int fid = id; _src?.Dispatcher.BeginInvoke(new Action(() => Fire(fid))); }
                }
            }
            return CallNextHookEx(_llHook, code, w, l);
        }

        /// <summary>Once per press: the registered hotkey and the hook can both report the same key.</summary>
        private void Fire(int id)
        {
            if (_watched.ContainsKey(id))
            {
                long now = Environment.TickCount64;
                if (_lastFired.TryGetValue(id, out long t) && now - t < 400) return;
                _lastFired[id] = now;
            }
            HotkeyIdPressed?.Invoke(id);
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
            SetKeyHook(false);
        }
    }
}
