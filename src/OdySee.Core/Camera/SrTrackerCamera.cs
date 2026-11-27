using System;
using System.Collections.Generic;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace OdySee.Camera
{
    /// <summary>
    /// Reads the camera frames the LeiaSR "SR Eye Tracker" service publishes in shared memory, so other apps (hand
    /// tracking) can see the camera <b>while eye tracking and 3D keep running</b>. Read-only; nothing is written.
    /// <para>Layout (reverse engineered from SimulatedRealityCameras.dll 1.36.4, SR::SharedMemoryCamera; docs/10-hand-tracking.md):</para>
    /// <code>
    /// Global\SREyetrackerCamera        section, 0x7E90400 bytes (clients open it FILE_MAP_READ)
    /// Global\SREyetrackerCameraMutex   held while the writer updates / a reader copies
    /// Global\SREyetrackerCameraEvent   signalled per new frame set (we poll instead, so we never steal a wake-up)
    /// +0      u8   count                     number of images (stereo: 2 = left, right; index = streamId)
    /// +1      count × { 0x38-byte header, pixels }
    ///         +0x00 u64 frameId   +0x08 u64 time   +0x20 rows   +0x28 cols   +0x30 OpenCV type (CV_8UC1 = 0, CV_8UC3 = 16 …)
    ///         +0x38 rows × cols × elemSize bytes, continuous
    /// </code>
    /// Frames of equal height are placed side by side (left | right) and converted to BGRA, like the USB view of the camera.
    /// </summary>
    public sealed unsafe class SrTrackerCamera : ICameraSource
    {
        public const string DefaultName = @"Global\SREyetrackerCamera";
        public const long SectionSize = 0x7E90400;
        public const int HeaderSize = 0x38;

        private readonly string _name;
        private MemoryMappedFile _mmf;
        private MemoryMappedViewAccessor _view;
        private byte* _base;
        private long _length;
        private Mutex _mutex;
        private Thread _thread;
        private volatile bool _stop;
        private ulong _lastFrameId = ulong.MaxValue;

        public int Width { get; private set; }
        public int Height { get; private set; }
        public string NativeFormat { get; private set; } = "SR shared memory";
        public long FramesRead { get; private set; }
        public event Action<CameraFrame> FrameArrived;
        public event Action<Exception> Failed;

        /// <summary>Poll interval; the tracker camera runs at about 60 fps.</summary>
        public int PollMs { get; set; } = 4;

        private SrTrackerCamera(string name) { _name = name; }

        /// <summary>The shared-memory pseudo camera for camera lists.</summary>
        public static CameraInfo Info => new CameraInfo { Name = "[Odyssey tracker · shared] 3D and eye tracking stay on", SymbolicLink = DefaultName, IsSharedTracker = true, Index = -1 };

        /// <summary>True if the eye tracker's frame section exists and can be opened for reading.</summary>
        public static bool IsAvailable(out string reason, string name = DefaultName)
        {
            try
            {
                using (MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read)) { }
                reason = null; return true;
            }
            catch (System.IO.FileNotFoundException) { reason = "eye tracker frames not published (SR Eye Tracker not running?)"; }
            catch (UnauthorizedAccessException) { reason = "access to " + name + " denied"; }
            catch (Exception ex) { reason = ex.Message; }
            return false;
        }

        /// <summary>
        /// True if the eye tracker is publishing frames right now (the frame id changes within <paramref name="ms"/>).
        /// The section exists whenever the SR Eye Tracker service runs, but frames only flow while an SR app (3D) uses
        /// eye tracking (verified on an Odyssey 3D, LeiaSR 1.36.4).
        /// </summary>
        public static bool IsLive(int ms = 500, string name = DefaultName)
        {
            try
            {
                using var mmf = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
                using var v = mmf.CreateViewAccessor(0, 1 + 8, MemoryMappedFileAccess.Read);
                if (v.ReadByte(0) == 0) return false;
                ulong first = v.ReadUInt64(1);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < ms) { Thread.Sleep(15); if (v.ReadUInt64(1) != first) return true; }
            }
            catch { }
            return false;
        }

        public static SrTrackerCamera Open(string name = DefaultName)
        {
            var c = new SrTrackerCamera(name);
            try { c.Init(); } catch { c.Dispose(); throw; }
            return c;
        }

        private void Init()
        {
            _mmf = MemoryMappedFile.OpenExisting(_name, MemoryMappedFileRights.Read);
            _view = _mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            _view.SafeMemoryMappedViewHandle.AcquirePointer(ref _base);
            _base += _view.PointerOffset;
            _length = (long)_view.SafeMemoryMappedViewHandle.ByteLength - _view.PointerOffset;
            try { _mutex = Mutex.OpenExisting(_name + "Mutex"); } catch { _mutex = null; } // optional: fall back to a consistency check
            // read one frame synchronously so Width/Height are known (may be 0 if the tracker has not produced one yet)
            var first = TryRead();
            if (first != null) { Width = first.Width; Height = first.Height; }
            _thread = new Thread(Loop) { IsBackground = true, Name = "SrTrackerCamera" };
            _thread.Start();
        }

        private void Loop()
        {
            try
            {
                while (!_stop)
                {
                    var f = TryRead();
                    if (f != null)
                    {
                        Width = f.Width; Height = f.Height; FramesRead++;
                        FrameArrived?.Invoke(f);
                    }
                    Thread.Sleep(PollMs);
                }
            }
            catch (Exception ex) { if (!_stop) Failed?.Invoke(ex); }
        }

        /// <summary>Returns a new frame set, or null if nothing new is there.</summary>
        private CameraFrame TryRead()
        {
            if (_base == null || _length < 1 + HeaderSize) return null;
            // cheap check without the lock: has the first frame id changed?
            byte count = _base[0];
            if (count == 0 || count > 8) return null;
            ulong id = *(ulong*)(_base + 1);
            if (id == _lastFrameId) return null;

            bool locked = false;
            try
            {
                if (_mutex != null)
                {
                    try { locked = _mutex.WaitOne(20); }
                    catch (AbandonedMutexException) { locked = true; }
                    if (!locked) return null; // writer busy: try again next poll
                }
                var f = Decode(_base, _length, out ulong frameId);
                if (f == null) return null;
                if (_mutex == null && *(ulong*)(_base + 1) != frameId) return null; // changed while copying (no lock available)
                _lastFrameId = frameId;
                return f;
            }
            finally { if (locked) _mutex.ReleaseMutex(); }
        }

        private struct Img { public byte* Data; public int Rows, Cols, Channels, Depth; }

        /// <summary>Decodes one frame set from the shared block (also used by tests and the emulator).</summary>
        public static CameraFrame Decode(byte* p, long length, out ulong frameId)
        {
            frameId = 0;
            int count = p[0];
            if (count == 0 || count > 8) return null;
            long off = 1;
            var imgs = new List<Img>();
            long ts = 0;
            for (int i = 0; i < count; i++)
            {
                if (off + HeaderSize > length) return null;
                byte* h = p + off;
                if (i == 0) { frameId = *(ulong*)h; ts = (long)*(ulong*)(h + 8); }
                int rows = *(int*)(h + 0x20), cols = *(int*)(h + 0x28), type = *(int*)(h + 0x30);
                int depth = type & 7, channels = ((type >> 3) & 0x1FF) + 1;
                int depthBytes = depth <= 1 ? 1 : depth <= 3 ? 2 : depth <= 5 ? 4 : 8;
                if (rows <= 0 || cols <= 0 || rows > 4096 || cols > 8192 || channels > 4) return null;
                long size = (long)rows * cols * channels * depthBytes;
                if (off + HeaderSize + size > length) return null;
                if (depth != 0 && depth != 2) return null; // 8-bit or 16-bit unsigned only
                imgs.Add(new Img { Data = h + HeaderSize, Rows = rows, Cols = cols, Channels = channels, Depth = depth });
                off += HeaderSize + size;
            }
            // side by side when heights match, otherwise only the first image
            bool sbs = imgs.TrueForAll(m => m.Rows == imgs[0].Rows);
            if (!sbs) imgs.RemoveRange(1, imgs.Count - 1);
            int height = imgs[0].Rows, width = 0;
            foreach (var m in imgs) width += m.Cols;
            var f = new CameraFrame { Width = width, Height = height, Stride = width * 4, Bgra = new byte[width * 4 * height], Timestamp100ns = ts };
            int x0 = 0;
            fixed (byte* dst0 = f.Bgra)
            {
                foreach (var m in imgs)
                {
                    int bpp = m.Channels * (m.Depth == 2 ? 2 : 1);
                    for (int y = 0; y < m.Rows; y++)
                    {
                        byte* s = m.Data + (long)y * m.Cols * bpp;
                        byte* d = dst0 + (long)y * f.Stride + x0 * 4;
                        for (int x = 0; x < m.Cols; x++, d += 4, s += bpp)
                        {
                            byte b, g, r;
                            if (m.Depth == 2) { b = s[1]; g = m.Channels > 1 ? s[3] : b; r = m.Channels > 2 ? s[5] : b; } // 16-bit: high byte
                            else if (m.Channels == 1) { b = g = r = s[0]; }
                            else { b = s[0]; g = s[1]; r = m.Channels > 2 ? s[2] : s[1]; }        // OpenCV order is BGR
                            d[0] = b; d[1] = g; d[2] = r; d[3] = 255;
                        }
                    }
                    x0 += m.Cols;
                }
            }
            return f;
        }

        /// <summary>Writes a frame set in the tracker's layout (for tests and the emulator). Images are 8-bit, 1 or 3 channels.</summary>
        public static void Encode(byte* p, long length, ulong frameId, ulong time, params (int rows, int cols, int channels, byte[] data)[] images)
        {
            long off = 1;
            for (int i = 0; i < images.Length; i++)
            {
                var (rows, cols, ch, data) = images[i];
                long size = (long)rows * cols * ch;
                if (off + HeaderSize + size > length) throw new ArgumentException("block too small");
                byte* h = p + off;
                for (int k = 0; k < HeaderSize; k++) h[k] = 0;
                *(ulong*)h = frameId; *(ulong*)(h + 8) = time;
                *(long*)(h + 0x20) = rows; *(long*)(h + 0x28) = cols; *(long*)(h + 0x30) = (ch - 1) << 3; // CV_8UC(ch)
                fixed (byte* s = data) Buffer.MemoryCopy(s, h + HeaderSize, size, size);
                off += HeaderSize + size;
            }
            p[0] = (byte)images.Length;
        }

        public void Dispose()
        {
            _stop = true;
            try { _thread?.Join(500); } catch { }
            if (_base != null) { try { _view.SafeMemoryMappedViewHandle.ReleasePointer(); } catch { } _base = null; }
            _view?.Dispose(); _mmf?.Dispose(); _mutex?.Dispose();
        }
    }
}
