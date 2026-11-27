using System.Runtime.InteropServices;

namespace OdySee.Convert.Native
{
    /// <summary>
    /// Hides the Windows mouse pointer while the 3D desktop covers the screen. The pointer is drawn by Windows on top of
    /// everything and is not woven, so on a lenticular 3D panel it looks doubled; OdySee draws its own cursor into both
    /// views instead. Every system cursor shape is replaced by a transparent one; <see cref="Restore"/> reloads the user's
    /// cursor scheme (SPI_SETCURSORS). Restored on stop, on process exit, and by the hub at start-up after a crash
    /// (a marker file records that cursors are hidden).
    /// </summary>
    public static class SystemCursor
    {
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr CreateCursor(IntPtr hInst, int xHot, int yHot, int w, int h, byte[] andPlane, byte[] xorPlane);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetSystemCursor(IntPtr hcur, uint id);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SystemParametersInfoW(uint action, uint param, IntPtr pv, uint winIni);

        // OCR_NORMAL, IBEAM, WAIT, CROSS, UP, SIZENWSE, SIZENESW, SIZEWE, SIZENS, SIZEALL, NO, HAND, APPSTARTING, HELP
        private static readonly uint[] Ids = { 32512, 32513, 32514, 32515, 32516, 32642, 32643, 32644, 32645, 32646, 32648, 32649, 32650, 32651 };
        private static readonly object Gate = new object();
        private static bool _hidden, _hooked;

        private static string Marker => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "cursor-hidden");

        public static bool IsHidden { get { lock (Gate) return _hidden; } }

        public static void Hide()
        {
            lock (Gate)
            {
                if (_hidden) return;
                try { Directory.CreateDirectory(Path.GetDirectoryName(Marker)); File.WriteAllText(Marker, DateTime.Now.ToString("o")); } catch { }
                var and = new byte[32 * 32 / 8]; for (int i = 0; i < and.Length; i++) and[i] = 0xFF; // transparent
                var xor = new byte[32 * 32 / 8];
                foreach (var id in Ids)
                {
                    var c = CreateCursor(IntPtr.Zero, 0, 0, 32, 32, and, xor); // SetSystemCursor takes ownership: one per shape
                    if (c != IntPtr.Zero) SetSystemCursor(c, id);
                }
                _hidden = true;
                if (!_hooked) { _hooked = true; AppDomain.CurrentDomain.ProcessExit += (_, __) => Restore(); }
            }
        }

        public static void Restore()
        {
            lock (Gate)
            {
                SystemParametersInfoW(0x0057 /*SPI_SETCURSORS*/, 0, IntPtr.Zero, 0);
                _hidden = false;
                try { if (File.Exists(Marker)) File.Delete(Marker); } catch { }
            }
        }

        /// <summary>Call at application start: restores the cursors if a previous run hid them and did not get to restore them.</summary>
        public static void RestoreIfLeftHidden()
        {
            try { if (File.Exists(Marker)) Restore(); } catch { }
        }
    }
}
