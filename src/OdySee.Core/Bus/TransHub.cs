using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using OdySee.Native;

namespace OdySee.Bus
{
    /// <summary>
    /// Byte-compatible re-implementation of the named shared-memory "p2p hub" used by
    /// txBridge.dll and mtkDeviceProxy.exe (docs/re/01-device-protocol.md §2).
    /// <para>Registry: <c>Local\p2pHubSharedMemory_&lt;bus&gt;</c> (0x1008 bytes) + <c>Local\p2pHubMutex_&lt;bus&gt;</c>.</para>
    /// <para>Queues: <c>Local\p2pSharedMemory_&lt;node&gt;</c> (0x4218 bytes) + <c>p2pMutex_</c> + <c>p2pSemaphore_</c>.</para>
    /// </summary>
    public sealed class BusRegistry : IDisposable
    {
        public const int RegistrySize = 0x1008;
        public const int MaxNodes = 64;
        public const int NameLen = 64;

        public string BusName { get; }
        private IntPtr _mutex, _map, _view;

        private BusRegistry(string bus) { BusName = bus; }

        /// <summary>Opens or creates the registry the same way the proxy does.</summary>
        public static BusRegistry OpenOrCreate(string bus)
        {
            var r = new BusRegistry(bus);
            r._mutex = Win32.CreateMutexA(IntPtr.Zero, false, @"Local\p2pHubMutex_" + bus);
            if (r._mutex == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateMutex(p2pHubMutex)");
            r._map = Win32.CreateFileMappingA(Win32.INVALID_HANDLE_VALUE, IntPtr.Zero, Win32.PAGE_READWRITE, 0, RegistrySize, @"Local\p2pHubSharedMemory_" + bus);
            if (r._map == IntPtr.Zero) { r.Dispose(); throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateFileMapping(p2pHubSharedMemory)"); }
            r._view = Win32.MapViewOfFile(r._map, Win32.FILE_MAP_ALL_ACCESS, 0, 0, (UIntPtr)RegistrySize);
            if (r._view == IntPtr.Zero) { r.Dispose(); throw new Win32Exception(Marshal.GetLastWin32Error(), "MapViewOfFile(registry)"); }
            r.Lock();
            try
            {
                // The proxy checks GetLastError()==ERROR_ALREADY_EXISTS after WaitForSingleObject; a zero
                // attach count is the more robust signal that we are the creator.
                if (Marshal.ReadInt32(r._view, 0) == 0)
                {
                    Marshal.WriteInt32(r._view, 0, 1);
                    Marshal.WriteInt32(r._view, 4, 0);
                    Zero(r._view + 8, 0x1000);
                }
                else Marshal.WriteInt32(r._view, 0, Marshal.ReadInt32(r._view, 0) + 1);
            }
            finally { r.Unlock(); }
            return r;
        }

        /// <summary>True if any process currently holds this bus registry open.</summary>
        public static bool Exists(string bus)
        {
            IntPtr h = Win32.OpenFileMappingA(Win32.FILE_MAP_ALL_ACCESS, false, @"Local\p2pHubSharedMemory_" + bus);
            if (h == IntPtr.Zero) return false;
            Win32.CloseHandle(h);
            return true;
        }

        public int AttachCount { get { Lock(); try { return Marshal.ReadInt32(_view, 0); } finally { Unlock(); } } }

        public List<string> Nodes
        {
            get
            {
                Lock();
                try
                {
                    int n = Math.Min(Marshal.ReadInt32(_view, 4), MaxNodes);
                    var list = new List<string>(n);
                    for (int i = 0; i < n; i++) list.Add(ReadName(i));
                    return list;
                }
                finally { Unlock(); }
            }
        }

        public void Register(string node)
        {
            Lock();
            try
            {
                int n = Marshal.ReadInt32(_view, 4);
                for (int i = 0; i < n; i++) if (ReadName(i) == node) return;
                if (n >= MaxNodes) throw new InvalidOperationException("Bus registry is full (64 nodes).");
                WriteName(n, node);
                Marshal.WriteInt32(_view, 4, n + 1);
            }
            finally { Unlock(); }
        }

        public void Unregister(string node)
        {
            Lock();
            try
            {
                int n = Marshal.ReadInt32(_view, 4);
                for (int i = 0; i < n; i++)
                {
                    if (ReadName(i) != node) continue;
                    for (int j = i; j < n - 1; j++) WriteName(j, ReadName(j + 1));
                    WriteName(n - 1, "");
                    Marshal.WriteInt32(_view, 4, n - 1);
                    return;
                }
            }
            finally { Unlock(); }
        }

        private string ReadName(int i)
        {
            var buf = new byte[NameLen];
            Marshal.Copy(_view + 8 + i * NameLen, buf, 0, NameLen);
            int z = Array.IndexOf(buf, (byte)0); if (z < 0) z = NameLen;
            return Encoding.ASCII.GetString(buf, 0, z);
        }

        private void WriteName(int i, string name)
        {
            var buf = new byte[NameLen];
            var src = Encoding.ASCII.GetBytes(name ?? "");
            Array.Copy(src, buf, Math.Min(src.Length, NameLen - 1));
            Marshal.Copy(buf, 0, _view + 8 + i * NameLen, NameLen);
        }

        private void Lock() { if (Win32.WaitForSingleObject(_mutex, 5000) != Win32.WAIT_OBJECT_0) throw new TimeoutException("p2pHubMutex_" + BusName); }
        private void Unlock() { Win32.ReleaseMutex(_mutex); }
        internal static void Zero(IntPtr p, int len) { var z = new byte[len]; Marshal.Copy(z, 0, p, len); }

        public void Dispose()
        {
            if (_view != IntPtr.Zero) { Win32.UnmapViewOfFile(_view); _view = IntPtr.Zero; }
            if (_map != IntPtr.Zero) { Win32.CloseHandle(_map); _map = IntPtr.Zero; }
            if (_mutex != IntPtr.Zero) { Win32.CloseHandle(_mutex); _mutex = IntPtr.Zero; }
        }
    }

    /// <summary>One node queue (<c>Local\p2pSharedMemory_&lt;node&gt;</c>): a 32-slot ring of ≤512-byte messages.</summary>
    public sealed class NodeQueue : IDisposable
    {
        public const int QueueSize = 0x4218;
        public const int HeaderSize = 0x18;
        public const int SlotSize = 0x210;
        public const int Capacity = 32;
        public const int MaxPayload = 0x200;

        public string Node { get; }
        private IntPtr _sem, _mutex, _map, _view;

        private NodeQueue(string node) { Node = node; }

        public static NodeQueue OpenOrCreate(string node)
        {
            var q = new NodeQueue(node);
            q._sem = Win32.CreateSemaphoreA(IntPtr.Zero, 0, Capacity, @"Local\p2pSemaphore_" + node);
            if (q._sem == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateSemaphore(p2pSemaphore)");
            q._mutex = Win32.CreateMutexA(IntPtr.Zero, false, @"Local\p2pMutex_" + node);
            if (q._mutex == IntPtr.Zero) { q.Dispose(); throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateMutex(p2pMutex)"); }
            q._map = Win32.CreateFileMappingA(Win32.INVALID_HANDLE_VALUE, IntPtr.Zero, Win32.PAGE_READWRITE, 0, QueueSize, @"Local\p2pSharedMemory_" + node);
            int err = Marshal.GetLastWin32Error();
            if (q._map == IntPtr.Zero) { q.Dispose(); throw new Win32Exception(err, "CreateFileMapping(p2pSharedMemory)"); }
            q._view = Win32.MapViewOfFile(q._map, Win32.FILE_MAP_ALL_ACCESS, 0, 0, (UIntPtr)QueueSize);
            if (q._view == IntPtr.Zero) { q.Dispose(); throw new Win32Exception(Marshal.GetLastWin32Error(), "MapViewOfFile(queue)"); }
            if (err != Win32.ERROR_ALREADY_EXISTS)
            {
                q.Lock();
                try
                {
                    Marshal.WriteInt32(q._view, 0x00, 0);
                    Marshal.WriteInt32(q._view, 0x04, 0);
                    Marshal.WriteInt32(q._view, 0x08, Capacity);
                    Marshal.WriteInt32(q._view, 0x0C, 0);
                    Marshal.WriteInt32(q._view, 0x10, 0);
                    Marshal.WriteInt32(q._view, 0x14, 0);
                    BusRegistry.Zero(q._view + HeaderSize, QueueSize - HeaderSize);
                }
                finally { q.Unlock(); }
            }
            return q;
        }

        public int Count { get { Lock(); try { return Marshal.ReadInt32(_view, 0x14); } finally { Unlock(); } } }

        /// <summary>Enqueues one message exactly like mtkDeviceProxy's sender (FUN_00408330).</summary>
        public void Enqueue(byte[] data)
        {
            int len = Math.Min(data.Length, MaxPayload);
            bool signal;
            Lock();
            try
            {
                int cap = Marshal.ReadInt32(_view, 0x08); if (cap <= 0 || cap > Capacity) cap = Capacity;
                int count = Marshal.ReadInt32(_view, 0x14);
                if (count == cap) Marshal.WriteInt32(_view, 0x10, (Marshal.ReadInt32(_view, 0x10) + 1) % cap); // overwrite oldest
                else Marshal.WriteInt32(_view, 0x14, count + 1);
                int w = Marshal.ReadInt32(_view, 0x0C);
                IntPtr slot = _view + HeaderSize + w * SlotSize;
                Marshal.WriteInt64(slot, 0, (long)Win32.GetTickCount64());
                Marshal.WriteInt32(slot, 8, len);
                Marshal.Copy(data, 0, slot + 12, len);
                Marshal.WriteInt32(_view, 0x0C, (w + 1) % cap);
                int state = Marshal.ReadInt32(_view, 0);
                signal = state != 2;
                if (state == 1) Marshal.WriteInt32(_view, 0, 2);
            }
            finally { Unlock(); }
            if (signal) Win32.ReleaseSemaphore(_sem, 1, IntPtr.Zero);
        }

        public void Enqueue(string text) { Enqueue(Encoding.ASCII.GetBytes(text)); }

        /// <summary>Blocks up to <paramref name="timeoutMs"/> for one message. Returns null on timeout; throws <see cref="OperationCanceledException"/> on a termination signal.</summary>
        public byte[] Dequeue(uint timeoutMs)
        {
            uint w = Win32.WaitForSingleObject(_sem, timeoutMs);
            if (w == Win32.WAIT_TIMEOUT) return null;
            if (w != Win32.WAIT_OBJECT_0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Wait(p2pSemaphore)");
            Lock();
            try
            {
                if (Marshal.ReadInt32(_view, 0) != 0) { Marshal.WriteInt32(_view, 4, 1); throw new OperationCanceledException("Bus node '" + Node + "' received termination signal."); }
                int cap = Marshal.ReadInt32(_view, 0x08); if (cap <= 0 || cap > Capacity) cap = Capacity;
                int count = Marshal.ReadInt32(_view, 0x14);
                if (count <= 0) return null; // semaphore/count drift (e.g. overwritten slots): nothing to read
                int r = Marshal.ReadInt32(_view, 0x10);
                Marshal.WriteInt32(_view, 0x10, (r + 1) % cap);
                Marshal.WriteInt32(_view, 0x14, count - 1);
                IntPtr slot = _view + HeaderSize + r * SlotSize;
                int len = Math.Max(0, Math.Min(Marshal.ReadInt32(slot, 8), MaxPayload));
                var buf = new byte[len];
                Marshal.Copy(slot + 12, buf, 0, len);
                return buf;
            }
            finally { Unlock(); }
        }

        /// <summary>Sets the termination flag so a blocked reader of this node returns (what the official code does on shutdown).</summary>
        public void SignalTerminate()
        {
            Lock(); try { Marshal.WriteInt32(_view, 0, 1); } finally { Unlock(); }
            Win32.ReleaseSemaphore(_sem, 1, IntPtr.Zero);
        }

        /// <summary>Clears a previous termination flag (needed when re-using a node name in the same session).</summary>
        public void ResetState() { Lock(); try { Marshal.WriteInt32(_view, 0, 0); Marshal.WriteInt32(_view, 4, 0); } finally { Unlock(); } }

        private void Lock() { if (Win32.WaitForSingleObject(_mutex, 5000) != Win32.WAIT_OBJECT_0) throw new TimeoutException("p2pMutex_" + Node); }
        private void Unlock() { Win32.ReleaseMutex(_mutex); }

        public void Dispose()
        {
            if (_view != IntPtr.Zero) { Win32.UnmapViewOfFile(_view); _view = IntPtr.Zero; }
            if (_map != IntPtr.Zero) { Win32.CloseHandle(_map); _map = IntPtr.Zero; }
            if (_mutex != IntPtr.Zero) { Win32.CloseHandle(_mutex); _mutex = IntPtr.Zero; }
            if (_sem != IntPtr.Zero) { Win32.CloseHandle(_sem); _sem = IntPtr.Zero; }
        }
    }

    /// <summary>A named participant on a bus: registers itself and can broadcast like the official nodes.</summary>
    public sealed class BusNode : IDisposable
    {
        public BusRegistry Registry { get; }
        public NodeQueue Inbox { get; }
        public string Name => Inbox.Node;

        public BusNode(string bus, string name)
        {
            Registry = BusRegistry.OpenOrCreate(bus);
            Inbox = NodeQueue.OpenOrCreate(name);
            Inbox.ResetState();
            Registry.Register(name);
        }

        /// <summary>Broadcast to every registered node except this one (the official semantics).</summary>
        public void Broadcast(string text)
        {
            foreach (var n in Registry.Nodes)
            {
                if (n == Name || n.Length == 0) continue;
                SendTo(n, text);
            }
        }

        /// <summary>Unicast into one node's queue (does not require it to be registered).</summary>
        public static void SendTo(string node, string text)
        {
            using (var q = NodeQueue.OpenOrCreate(node)) q.Enqueue(text);
        }

        public void Dispose()
        {
            try { Registry.Unregister(Name); } catch { /* best effort */ }
            Inbox.Dispose();
            Registry.Dispose();
        }
    }
}
