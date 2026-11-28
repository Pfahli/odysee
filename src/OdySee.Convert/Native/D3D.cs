using System.Runtime.InteropServices;
using System.Text;

namespace OdySee.Convert.Native
{
    /// <summary>
    /// Minimal D3D11 / DXGI access through raw COM vtables (no SharpDX/Vortice/NuGet). Slot numbers follow the SDK headers
    /// (d3d11.h, dxgi1_2.h): IUnknown 0–2, then each interface's methods in declaration order.
    /// </summary>
    internal static unsafe class D3D
    {
        // ---------------------------------------------------------------- COM helpers
        public static void* Fn(IntPtr obj, int slot) => (*(void***)obj)[slot];
        public static uint Release(IntPtr p) => p == IntPtr.Zero ? 0 : ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Fn(p, 2))(p);
        public static int QI(IntPtr p, Guid iid, out IntPtr result)
        {
            IntPtr r; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Fn(p, 0))(p, &iid, &r);
            result = r; return hr;
        }
        public static void Check(int hr, string what) { if (hr < 0) throw new COMException(what + " failed (0x" + hr.ToString("X8") + ")", hr); }

        // ---------------------------------------------------------------- GUIDs
        public static readonly Guid IID_IDXGIFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        public static readonly Guid IID_IDXGIFactory2 = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
        public static readonly Guid IID_IDXGIOutput1 = new Guid("00cddea8-939b-4b83-a340-a685226666cc");
        public static readonly Guid IID_ID3D11Texture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        public static readonly Guid IID_IDXGIDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");

        // ---------------------------------------------------------------- constants
        public const uint DXGI_FORMAT_R8G8B8A8_UNORM = 28, DXGI_FORMAT_B8G8R8A8_UNORM = 87, DXGI_FORMAT_R32_FLOAT = 41;
        public const uint D3D11_USAGE_DEFAULT = 0, D3D11_USAGE_DYNAMIC = 2, D3D11_USAGE_STAGING = 3;
        public const uint BIND_CONSTANT_BUFFER = 0x4, BIND_SHADER_RESOURCE = 0x8, BIND_RENDER_TARGET = 0x20;
        public const uint CPU_ACCESS_WRITE = 0x10000, CPU_ACCESS_READ = 0x20000;
        public const uint MAP_READ = 1, MAP_WRITE_DISCARD = 4;
        public const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027), DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
        public const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);

        [StructLayout(LayoutKind.Sequential)] public struct TEXTURE2D_DESC { public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags; }
        [StructLayout(LayoutKind.Sequential)] public struct BUFFER_DESC { public uint ByteWidth, Usage, BindFlags, CPUAccessFlags, MiscFlags, StructureByteStride; }
        [StructLayout(LayoutKind.Sequential)] public struct MAPPED { public IntPtr pData; public uint RowPitch, DepthPitch; }
        [StructLayout(LayoutKind.Sequential)] public struct VIEWPORT { public float X, Y, W, H, MinZ, MaxZ; }
        [StructLayout(LayoutKind.Sequential)]
        public struct SAMPLER_DESC
        {
            public uint Filter, AddressU, AddressV, AddressW; public float MipLODBias; public uint MaxAnisotropy, ComparisonFunc;
            public float B0, B1, B2, B3, MinLOD, MaxLOD;
        }
        [StructLayout(LayoutKind.Sequential)] public struct SWAP_CHAIN_DESC1 { public uint Width, Height, Format, Stereo, SampleCount, SampleQuality, BufferUsage, BufferCount, Scaling, SwapEffect, AlphaMode, Flags; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct OUTPUT_DESC
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public RECT Desktop; public int Attached; public uint Rotation; public IntPtr Monitor;
        }

        // ---------------------------------------------------------------- exports
        [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, int* levels, uint nLevels, uint sdk, IntPtr* device, int* level, IntPtr* context);
        [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(Guid* riid, IntPtr* factory);
        [DllImport("d3dcompiler_47.dll")] private static extern int D3DCompile(byte* src, IntPtr len, byte* name, IntPtr defines, IntPtr include, byte* entry, byte* target, uint f1, uint f2, IntPtr* code, IntPtr* errors);

        public static IntPtr CreateFactory()
        {
            Guid g = IID_IDXGIFactory1; IntPtr f; Check(CreateDXGIFactory1(&g, &f), "CreateDXGIFactory1"); return f;
        }

        /// <summary>Creates a D3D11 device (on the given adapter, or the default one) with BGRA support.</summary>
        public static (IntPtr device, IntPtr context) CreateDevice(IntPtr adapter, uint extraFlags = 0)
        {
            int* lv = stackalloc int[] { 0xb100, 0xb000 }; // 11_1, 11_0
            IntPtr dev, ctx; int fl;
            int hr = D3D11CreateDevice(adapter, adapter == IntPtr.Zero ? 1 : 0, IntPtr.Zero, 0x20 /*BGRA*/ | extraFlags, lv, 2, 7, &dev, &fl, &ctx);
            if (hr < 0) hr = D3D11CreateDevice(adapter, adapter == IntPtr.Zero ? 1 : 0, IntPtr.Zero, 0x20 | extraFlags, lv + 1, 1, 7, &dev, &fl, &ctx);
            Check(hr, "D3D11CreateDevice");
            return (dev, ctx);
        }

        // ---------------------------------------------------------------- DXGI enumeration
        public static int EnumAdapters1(IntPtr factory, uint i, out IntPtr adapter) { IntPtr a; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Fn(factory, 12))(factory, i, &a); adapter = a; return hr; }
        public static int EnumOutputs(IntPtr adapter, uint i, out IntPtr output) { IntPtr o; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Fn(adapter, 7))(adapter, i, &o); output = o; return hr; }
        public static OUTPUT_DESC OutputDesc(IntPtr output)
        {
            byte* buf = stackalloc byte[128];
            Check(((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)Fn(output, 7))(output, buf), "IDXGIOutput::GetDesc");
            return Marshal.PtrToStructure<OUTPUT_DESC>((IntPtr)buf);
        }
        public static string AdapterName(IntPtr adapter)
        {
            byte* buf = stackalloc byte[512];
            if (((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)Fn(adapter, 8))(adapter, buf) < 0) return "?";
            return new string((char*)buf).TrimEnd('\0');
        }

        // ---------------------------------------------------------------- ID3D11Device
        public static IntPtr CreateTexture2D(IntPtr dev, TEXTURE2D_DESC d, void* init = null, uint pitch = 0)
        {
            IntPtr t; long* sub = stackalloc long[3];
            void* pInit = null;
            if (init != null) { sub[0] = (long)init; ((uint*)(sub + 1))[0] = pitch; ((uint*)(sub + 1))[1] = 0; pInit = sub; }
            Check(((delegate* unmanaged[Stdcall]<IntPtr, TEXTURE2D_DESC*, void*, IntPtr*, int>)Fn(dev, 5))(dev, &d, pInit, &t), "CreateTexture2D");
            return t;
        }
        public static IntPtr CreateBuffer(IntPtr dev, BUFFER_DESC d)
        {
            IntPtr b; Check(((delegate* unmanaged[Stdcall]<IntPtr, BUFFER_DESC*, void*, IntPtr*, int>)Fn(dev, 3))(dev, &d, null, &b), "CreateBuffer"); return b;
        }
        public static IntPtr CreateSRV(IntPtr dev, IntPtr res) { IntPtr v; Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, IntPtr*, int>)Fn(dev, 7))(dev, res, null, &v), "CreateShaderResourceView"); return v; }
        public static IntPtr CreateRTV(IntPtr dev, IntPtr res) { IntPtr v; Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, IntPtr*, int>)Fn(dev, 9))(dev, res, null, &v), "CreateRenderTargetView"); return v; }
        public static IntPtr CreateVS(IntPtr dev, byte[] code) { IntPtr s; fixed (byte* c = code) Check(((delegate* unmanaged[Stdcall]<IntPtr, byte*, IntPtr, IntPtr, IntPtr*, int>)Fn(dev, 12))(dev, c, (IntPtr)code.Length, IntPtr.Zero, &s), "CreateVertexShader"); return s; }
        public static IntPtr CreatePS(IntPtr dev, byte[] code) { IntPtr s; fixed (byte* c = code) Check(((delegate* unmanaged[Stdcall]<IntPtr, byte*, IntPtr, IntPtr, IntPtr*, int>)Fn(dev, 15))(dev, c, (IntPtr)code.Length, IntPtr.Zero, &s), "CreatePixelShader"); return s; }
        public static IntPtr CreateSampler(IntPtr dev, SAMPLER_DESC d) { IntPtr s; Check(((delegate* unmanaged[Stdcall]<IntPtr, SAMPLER_DESC*, IntPtr*, int>)Fn(dev, 23))(dev, &d, &s), "CreateSamplerState"); return s; }

        // ---------------------------------------------------------------- ID3D11DeviceContext
        /// <summary>ID3D11DeviceContext::GenerateMips (texture created with BIND_RENDER_TARGET and RESOURCE_MISC_GENERATE_MIPS).</summary>
        public static void GenerateMips(IntPtr ctx, IntPtr srv) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Fn(ctx, 54))(ctx, srv);
        public static void PSSetSRVs(IntPtr ctx, params IntPtr[] v) { fixed (IntPtr* p = v) ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Fn(ctx, 8))(ctx, 0, (uint)v.Length, p); }
        public static void PSSetShader(IntPtr ctx, IntPtr s) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Fn(ctx, 9))(ctx, s, IntPtr.Zero, 0);
        public static void PSSetSampler(IntPtr ctx, IntPtr s) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Fn(ctx, 10))(ctx, 0, 1, &s);
        public static void VSSetShader(IntPtr ctx, IntPtr s) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Fn(ctx, 11))(ctx, s, IntPtr.Zero, 0);
        public static void Draw(IntPtr ctx, uint n) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, void>)Fn(ctx, 13))(ctx, n, 0);
        public static int Map(IntPtr ctx, IntPtr res, uint type, uint flags, out MAPPED m) { MAPPED mm; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, MAPPED*, int>)Fn(ctx, 14))(ctx, res, 0, type, flags, &mm); m = mm; return hr; }
        public static void Unmap(IntPtr ctx, IntPtr res) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Fn(ctx, 15))(ctx, res, 0);
        public static void PSSetCB(IntPtr ctx, IntPtr b) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Fn(ctx, 16))(ctx, 0, 1, &b);
        public static void IASetInputLayout(IntPtr ctx, IntPtr l) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Fn(ctx, 17))(ctx, l);
        public static void IASetTopology(IntPtr ctx, uint t) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, void>)Fn(ctx, 24))(ctx, t);
        public static void OMSetRT(IntPtr ctx, IntPtr rtv) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)Fn(ctx, 33))(ctx, 1, &rtv, IntPtr.Zero);
        public static void RSSetViewport(IntPtr ctx, VIEWPORT v) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, VIEWPORT*, void>)Fn(ctx, 44))(ctx, 1, &v);
        public static void CopyResource(IntPtr ctx, IntPtr dst, IntPtr src) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Fn(ctx, 47))(ctx, dst, src);
        public static void UpdateSubresource(IntPtr ctx, IntPtr res, void* data, uint pitch) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void*, void*, uint, uint, void>)Fn(ctx, 48))(ctx, res, 0, null, data, pitch, 0);
        public static void Flush(IntPtr ctx) => ((delegate* unmanaged[Stdcall]<IntPtr, void>)Fn(ctx, 111))(ctx);

        /// <summary>Premultiplied-alpha blending (ONE, INV_SRC_ALPHA) for overlays. D3D11_BLEND_DESC: 2 BOOLs + 8 × 32-byte targets.</summary>
        public static IntPtr CreatePremultipliedBlend(IntPtr dev)
        {
            byte* d = stackalloc byte[264];
            new Span<byte>(d, 264).Clear();
            int* rt = (int*)(d + 8);
            rt[0] = 1; rt[1] = 2; rt[2] = 6; rt[3] = 1; rt[4] = 2; rt[5] = 6; rt[6] = 1; // enable, ONE, INV_SRC_ALPHA, ADD (colour and alpha)
            d[8 + 28] = 0xF;                                                            // write mask RGBA
            IntPtr s; Check(((delegate* unmanaged[Stdcall]<IntPtr, byte*, IntPtr*, int>)Fn(dev, 20))(dev, d, &s), "CreateBlendState"); return s;
        }
        public static void ClearRTV(IntPtr ctx, IntPtr rtv, float r, float g, float b) { float* c = stackalloc float[4] { r, g, b, 1 }; ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, void>)Fn(ctx, 50))(ctx, rtv, c); }
        public static void VSSetCB(IntPtr ctx, IntPtr b) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Fn(ctx, 7))(ctx, 0, 1, &b);
        public static void OMSetBlendState(IntPtr ctx, IntPtr bs) { float* f = stackalloc float[4]; ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, uint, void>)Fn(ctx, 35))(ctx, bs, f, 0xFFFFFFFF); }

        // ---------------------------------------------------------------- swap chain
        public static IntPtr CreateSwapChainForHwnd(IntPtr factory2, IntPtr device, IntPtr hwnd, SWAP_CHAIN_DESC1 d)
        {
            IntPtr sc; Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, SWAP_CHAIN_DESC1*, void*, IntPtr, IntPtr*, int>)Fn(factory2, 15))(factory2, device, hwnd, &d, null, IntPtr.Zero, &sc), "CreateSwapChainForHwnd");
            return sc;
        }
        public static int Present(IntPtr sc, uint sync, uint flags) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)Fn(sc, 8))(sc, sync, flags);
        public static IntPtr GetBuffer(IntPtr sc)
        {
            Guid g = IID_ID3D11Texture2D; IntPtr t;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)Fn(sc, 9))(sc, 0, &g, &t), "GetBuffer"); return t;
        }
        public static int ResizeBuffers(IntPtr sc, uint w, uint h) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, uint, int>)Fn(sc, 13))(sc, 0, w, h, 0, 0);

        // ---------------------------------------------------------------- desktop duplication
        public static IntPtr DuplicateOutput(IntPtr output1, IntPtr device)
        {
            IntPtr d; Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Fn(output1, 22))(output1, device, &d), "DuplicateOutput"); return d;
        }
        public static int AcquireNextFrame(IntPtr dup, uint timeoutMs, byte* info, out IntPtr resource) { IntPtr r; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, byte*, IntPtr*, int>)Fn(dup, 8))(dup, timeoutMs, info, &r); resource = r; return hr; }
        public static int ReleaseFrame(IntPtr dup) => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Fn(dup, 14))(dup);
        public static TEXTURE2D_DESC TextureDesc(IntPtr tex) { TEXTURE2D_DESC d; ((delegate* unmanaged[Stdcall]<IntPtr, TEXTURE2D_DESC*, void>)Fn(tex, 10))(tex, &d); return d; }

        // ---------------------------------------------------------------- shader compiler
        public static byte[] Compile(string hlsl, string entry, string target)
        {
            byte[] src = Encoding.UTF8.GetBytes(hlsl), e = Encoding.ASCII.GetBytes(entry + "\0"), t = Encoding.ASCII.GetBytes(target + "\0"), n = Encoding.ASCII.GetBytes("odysee\0");
            IntPtr code, err;
            int hr;
            fixed (byte* s = src) fixed (byte* pe = e) fixed (byte* pt = t) fixed (byte* pn = n)
                hr = D3DCompile(s, (IntPtr)src.Length, pn, IntPtr.Zero, IntPtr.Zero, pe, pt, 1u << 15 /*OPTIMIZATION_LEVEL3*/, 0, &code, &err);
            if (hr < 0)
            {
                string msg = err != IntPtr.Zero ? Marshal.PtrToStringAnsi(BlobPtr(err), (int)BlobSize(err)) : "";
                Release(err); throw new InvalidOperationException("shader " + entry + ": " + msg);
            }
            var bytes = new byte[(int)BlobSize(code)];
            Marshal.Copy(BlobPtr(code), bytes, 0, bytes.Length);
            Release(code); Release(err);
            return bytes;
        }
        private static IntPtr BlobPtr(IntPtr b) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Fn(b, 3))(b);
        private static IntPtr BlobSize(IntPtr b) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Fn(b, 4))(b);
    }
}
