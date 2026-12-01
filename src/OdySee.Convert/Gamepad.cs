using System.Runtime.InteropServices;

namespace OdySee.Convert
{
    /// <summary>
    /// Game controller input through XInput (Xbox controllers and pads that register as one; most others via Steam Input):
    /// turns the D-pad, the left stick and the buttons into navigation actions with key-like repeat. Polled once per frame
    /// by the full-screen 3D views; nothing happens when no controller is connected.
    /// </summary>
    public sealed class Gamepad
    {
        public enum Action { None, Up, Down, Left, Right, Accept, Back, PageLeft, PageRight, Menu, Style, Toggle3D, OpenMenu, PrevSection, NextSection }

        [StructLayout(LayoutKind.Sequential)] private struct XINPUT_GAMEPAD { public ushort wButtons; public byte bLeftTrigger, bRightTrigger; public short sThumbLX, sThumbLY, sThumbRX, sThumbRY; }
        [StructLayout(LayoutKind.Sequential)] private struct XINPUT_STATE { public uint dwPacketNumber; public XINPUT_GAMEPAD Gamepad; }
        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")] private static extern uint GetState14(uint user, out XINPUT_STATE s);
        [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")] private static extern uint GetState910(uint user, out XINPUT_STATE s);

        private const ushort DUp = 0x1, DDown = 0x2, DLeft = 0x4, DRight = 0x8, Start = 0x10, BackBtn = 0x20, LB = 0x100, RB = 0x200, A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000;
        private const short Dead = 16000;

        private bool _useOld, _noXInput;
        private int _user = -1;
        private double _nextScan;
        private ushort _prevButtons, _prevHeld;
        private bool _chord;

        /// <summary>True while View and Menu are both held on any controller (the chord that opens OdySee's 3D panel).</summary>
        public static bool PanelChord()
        {
            for (uint u = 0; u < 4; u++)
            {
                XINPUT_STATE s = default; uint r;
                try { r = GetState14(u, out s); } catch { try { r = GetState910(u, out s); } catch { return false; } }
                if (r == 0 && (s.Gamepad.wButtons & (Start | BackBtn)) == (Start | BackBtn)) return true;
            }
            return false;
        }
        private Action _held = Action.None;
        private bool _lt, _rt;
        private double _heldSince, _lastRepeat;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        public bool Connected => _user >= 0;

        private bool Read(uint user, out XINPUT_STATE s)
        {
            s = default;
            if (_noXInput) return false;
            try { return (_useOld ? GetState910(user, out s) : GetState14(user, out s)) == 0; }
            catch (DllNotFoundException) { if (_useOld) _noXInput = true; else _useOld = true; return false; }
            catch (EntryPointNotFoundException) { _noXInput = true; return false; }
        }

        /// <summary>The navigation actions since the last call (usually 0 or 1).</summary>
        public List<Action> Poll()
        {
            var actions = new List<Action>();
            double now = _clock.Elapsed.TotalSeconds;
            XINPUT_STATE s = default;
            if (_user < 0 || !Read((uint)_user, out s))
            {
                _user = -1;
                if (now < _nextScan) return actions;
                _nextScan = now + 1.0;   // looking for a controller costs a little: once a second
                for (uint u = 0; u < 4; u++) if (Read(u, out s)) { _user = (int)u; break; }
                if (_user < 0) return actions;
            }
            var g = s.Gamepad;
            ushort pressed = (ushort)(g.wButtons & ~_prevButtons);
            _prevButtons = g.wButtons;
            if ((pressed & A) != 0) actions.Add(Action.Accept);
            // View + Menu held together opens OdySee's 3D panel (the Hub watches it, see PanelChord); alone, each acts when let go
            if ((g.wButtons & (Start | BackBtn)) == (Start | BackBtn)) _chord = true;
            ushort released = (ushort)(_prevHeld & ~g.wButtons); _prevHeld = g.wButtons;
            if ((released & Start) != 0 && !_chord) actions.Add(Action.OpenMenu);   // Menu (≡): the sections menu
            if ((pressed & B) != 0) actions.Add(Action.Back);
            if ((released & BackBtn) != 0 && !_chord) actions.Add(Action.Toggle3D);   // View: 3D on / off
            if ((g.wButtons & (Start | BackBtn)) == 0) _chord = false;
            if ((pressed & LB) != 0) actions.Add(Action.PageLeft);
            if ((pressed & RB) != 0) actions.Add(Action.PageRight);
            // triggers: previous / next section (Home, Movies, Games), once per pull
            bool lt = g.bLeftTrigger > 120, rt = g.bRightTrigger > 120;
            if (lt && !_lt) actions.Add(Action.PrevSection);
            if (rt && !_rt) actions.Add(Action.NextSection);
            _lt = lt; _rt = rt;
            if ((pressed & Y) != 0) actions.Add(Action.Menu);    // Y: background world
            if ((pressed & X) != 0) actions.Add(Action.Style);   // X: layout

            // directions repeat while held, like a key: first after 0.35 s, then every 0.12 s
            Action dir = (g.wButtons & DUp) != 0 || g.sThumbLY > Dead ? Action.Up
                : (g.wButtons & DDown) != 0 || g.sThumbLY < -Dead ? Action.Down
                : (g.wButtons & DLeft) != 0 || g.sThumbLX < -Dead ? Action.Left
                : (g.wButtons & DRight) != 0 || g.sThumbLX > Dead ? Action.Right
                : Action.None;
            if (dir != _held) { _held = dir; _heldSince = _lastRepeat = now; if (dir != Action.None) actions.Add(dir); }
            else if (dir != Action.None && now - _heldSince > 0.35 && now - _lastRepeat > 0.12) { _lastRepeat = now; actions.Add(dir); }
            return actions;
        }
    }
}
