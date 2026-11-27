using System.Runtime.InteropServices;

namespace OdySee.Hands
{
    /// <summary>Where gesture events go: the real Windows cursor, or a recorder for tests.</summary>
    public interface ICursorOutput
    {
        void Apply(GestureEvent e);
    }

    /// <summary>Moves/clicks the real cursor with SendInput (absolute coordinates over the whole virtual desktop).</summary>
    public sealed class SendInputCursor : ICursorOutput
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT { public uint type; public MOUSEINPUT mi; public uint pad1, pad2; } // union padded to KEYBDINPUT/HARDWAREINPUT size
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);

        private const uint MOVE = 0x0001, LEFTDOWN = 0x0002, LEFTUP = 0x0004, ABSOLUTE = 0x8000, VIRTUALDESK = 0x4000;
        private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

        /// <summary>Virtual desktop rectangle in physical pixels (all monitors).</summary>
        public static (int left, int top, int width, int height) VirtualScreen() =>
            (GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN), GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));

        public void Apply(GestureEvent e)
        {
            var (l, t, w, h) = VirtualScreen();
            int nx = (int)Math.Round((e.X - l) * 65535.0 / Math.Max(1, w - 1));
            int ny = (int)Math.Round((e.Y - t) * 65535.0 / Math.Max(1, h - 1));
            uint flags = MOVE | ABSOLUTE | VIRTUALDESK;
            if (e.Kind == GestureEventKind.Down) flags |= LEFTDOWN;
            if (e.Kind == GestureEventKind.Up) flags |= LEFTUP;
            var input = new INPUT { type = 0, mi = new MOUSEINPUT { dx = nx, dy = ny, dwFlags = flags } };
            SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
        }
    }

    /// <summary>Records events instead of moving the cursor (tests, dry-run "preview" mode in the hub).</summary>
    public sealed class RecordingCursor : ICursorOutput
    {
        public List<GestureEvent> Events { get; } = new List<GestureEvent>();
        public void Apply(GestureEvent e) => Events.Add(e);
    }

    /// <summary>Glue: landmark source → gesture engine → cursor output, one call per camera frame.</summary>
    public sealed class HandPointer
    {
        public IHandLandmarkSource Source { get; set; }
        public GestureEngine Engine { get; }
        public ICursorOutput Output { get; set; }
        /// <summary>When false, events are computed (for the overlay) but the cursor is not touched.</summary>
        public bool ControlCursor { get; set; }

        public HandPointer(GestureEngine engine, ICursorOutput output) { Engine = engine; Output = output; }

        public GestureFrame OnFrame(OdySee.Camera.CameraFrame frame, double t)
        {
            var hands = Source != null && Source.IsReady ? Source.Detect(frame, t) : Array.Empty<HandLandmarks>();
            var g = Engine.Process(hands, t);
            if (ControlCursor && Output != null) foreach (var e in g.Events) Output.Apply(e);
            return g;
        }
    }
}
