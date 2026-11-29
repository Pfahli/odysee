// Direct3D 11: copy the game's left|right back buffer into an input texture, let the SR weaver draw the woven image back
// into the back buffer. Runs inside its own device-context state, so the game's bindings are untouched.
#include "Layer.h"

namespace layer
{
    template <class T> static void SafeRelease(T*& p) { if (p) { p->Release(); p = nullptr; } }

    struct Dx11
    {
        IDXGISwapChain* sc = nullptr;              // not owned (identity only)
        ID3D11Device* dev = nullptr;
        ID3D11DeviceContext* ctx = nullptr;
        ID3D11DeviceContext1* ctx1 = nullptr;
        ID3DDeviceContextState* state = nullptr;
        ID3D11Texture2D* input = nullptr;
        ID3D11Texture2D* resolved = nullptr;       // MSAA back buffers only
        ID3D11ShaderResourceView* srv = nullptr;
        ID3D11RenderTargetView* rtv = nullptr;
        ID3D11Texture2D* rtvFor = nullptr;         // identity of the back buffer the RTV belongs to
        UINT w = 0, h = 0; DXGI_FORMAT fmt = DXGI_FORMAT_UNKNOWN;
        sr::IDX11Weaver1* weaver = nullptr;
        bool inputSet = false, failed = false;
        int faults = 0;                            // access violations while weaving this swap chain
        int latency = -1;
        HWND hwnd = nullptr;
    };
    static Dx11 s11;

    static void ReleaseBuffers11()
    {
        SafeRelease(s11.rtv); s11.rtvFor = nullptr;
    }

    static void DestroyWeaver11(sr::IDX11Weaver1* w) { __try { w->destroy(); } __except (EXCEPTION_EXECUTE_HANDLER) {} }
    static int CreateWeaver11(ID3D11DeviceContext* ctx, HWND hwnd, sr::IDX11Weaver1** out)
    {
        __try { return SrCreateDX11()(SrContext(), ctx, hwnd, out); }
        __except (EXCEPTION_EXECUTE_HANDLER) { return -2; }
    }

    // Each step of a woven frame on its own guard: an access violation (Geo-11 in hook mode intercepts the context's calls)
    // is caught where it happens and named in the log, and the game's own context state is always put back afterwards.
    static DWORD TryCopy11(ID3D11Resource* src, FrameMode m);
    static DWORD TryStep(int step, sr::IDX11Weaver1* w, ID3D11Device* dev, bool lens)
    {
        __try
        {
            switch (step)
            {
            case 1: w->setLatencyInFrames((uint64_t)g_set.latencyFrames); break;
            case 2: w->setInputViewTexture(s11.srv, (int)(s11.w / 2), (int)s11.h, ViewFormatOf(s11.fmt)); break;
            case 3: w->weave(); break;
            case 4: SrSetLens(lens); break;
            case 5: Geo11Frame(dev); break;
            }
            return 0;
        }
        __except (EXCEPTION_EXECUTE_HANDLER) { return GetExceptionCode(); }
    }
    static const char* StepName(int step)
    {
        static const char* n[] = { "copying the frame", "latency", "input texture", "weave", "lens", "Geo-11 depth values", "binding the back buffer", "giving the game its state back" };
        return step >= 0 && step <= 7 ? n[step] : "?";
    }
    static bool Fault11(int step, DWORD code)
    {
        if (!code) return false;
        if (++s11.faults <= 5) Log("exception 0x%08lx in step '%s' (frame not woven)", code, StepName(step));
        if (s11.faults == 3) { s11.failed = true; Log("weaving off for this swap chain after 3 faults (the game keeps running unwoven)"); }
        return true;
    }

    static void ReleaseAll11()
    {
        ReleaseBuffers11();
        SafeRelease(s11.srv); SafeRelease(s11.input); SafeRelease(s11.resolved);
        if (s11.weaver) { DestroyWeaver11(s11.weaver); s11.weaver = nullptr; }
        SafeRelease(s11.state); SafeRelease(s11.ctx1); SafeRelease(s11.ctx); SafeRelease(s11.dev);
        s11 = Dx11{};
    }

    void Release11(IDXGISwapChain* sc) { if (sc == s11.sc) ReleaseBuffers11(); }

    static bool CreateInput11(const D3D11_TEXTURE2D_DESC& bd)
    {
        SafeRelease(s11.srv); SafeRelease(s11.input); SafeRelease(s11.resolved);
        D3D11_TEXTURE2D_DESC d{};
        d.Width = bd.Width; d.Height = bd.Height; d.MipLevels = 1; d.ArraySize = 1;
        d.Format = TypelessOf(bd.Format); d.SampleDesc.Count = 1; d.Usage = D3D11_USAGE_DEFAULT; d.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        if (FAILED(s11.dev->CreateTexture2D(&d, nullptr, &s11.input))) return false;
        if (bd.SampleDesc.Count > 1)
        {
            D3D11_TEXTURE2D_DESC r = d; r.BindFlags = 0;
            if (FAILED(s11.dev->CreateTexture2D(&r, nullptr, &s11.resolved))) return false;
        }
        D3D11_SHADER_RESOURCE_VIEW_DESC v{};
        v.Format = ViewFormatOf(bd.Format); v.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D; v.Texture2D.MipLevels = 1;
        if (FAILED(s11.dev->CreateShaderResourceView(s11.input, &v, &s11.srv))) return false;
        s11.w = bd.Width; s11.h = bd.Height; s11.fmt = bd.Format; s11.inputSet = false;
        Log("D3D11 input %ux%u (views %ux%u), format %d%s", bd.Width, bd.Height, bd.Width / 2, bd.Height, (int)bd.Format, bd.SampleDesc.Count > 1 ? ", MSAA resolved" : "");
        return true;
    }

    static void CopyViews11(ID3D11Resource* src, FrameMode m)
    {
        UINT half = s11.w / 2;
        if (m.weave3D && !m.swap) { s11.ctx->CopyResource(s11.input, src); return; }
        D3D11_BOX left{ 0, 0, 0, half, s11.h, 1 }, right{ half, 0, 0, half * 2, s11.h, 1 };
        if (!m.weave3D)
        {
            // flat: the left view for both eyes
            s11.ctx->CopySubresourceRegion(s11.input, 0, 0, 0, 0, src, 0, &left);
            s11.ctx->CopySubresourceRegion(s11.input, 0, half, 0, 0, src, 0, &left);
        }
        else
        {
            s11.ctx->CopySubresourceRegion(s11.input, 0, 0, 0, 0, src, 0, &right);
            s11.ctx->CopySubresourceRegion(s11.input, 0, half, 0, 0, src, 0, &left);
        }
    }

    // binds the back buffer for the weaver (in our context state when there is one) / puts the game's state back
    static DWORD TryBind11(bool bind, UINT w, UINT h, ID3DDeviceContextState** prev)
    {
        __try
        {
            if (bind)
            {
                if (s11.state) s11.ctx1->SwapDeviceContextState(s11.state, prev);
                s11.ctx->OMSetRenderTargets(1, &s11.rtv, nullptr);
                D3D11_VIEWPORT vp{ 0, 0, (float)w, (float)h, 0, 1 };
                s11.ctx->RSSetViewports(1, &vp);
            }
            else if (s11.state) { s11.ctx->ClearState(); s11.ctx1->SwapDeviceContextState(*prev, nullptr); if (*prev) { (*prev)->Release(); *prev = nullptr; } }
            else s11.ctx->OMSetRenderTargets(0, nullptr, nullptr);
            return 0;
        }
        __except (EXCEPTION_EXECUTE_HANDLER) { return GetExceptionCode(); }
    }

    static DWORD TryCopy11(ID3D11Resource* src, FrameMode m)
    {
        __try
        {
            if (s11.resolved) { s11.ctx->ResolveSubresource(s11.resolved, 0, src, 0, ViewFormatOf(s11.fmt)); src = s11.resolved; }
            CopyViews11(src, m);
            return 0;
        }
        __except (EXCEPTION_EXECUTE_HANDLER) { return GetExceptionCode(); }
    }

    bool Weave11(IDXGISwapChain* sc)
    {
        if (sc != s11.sc)
        {
            ID3D11Device* dev = nullptr;
            if (FAILED(sc->GetDevice(__uuidof(ID3D11Device), (void**)&dev)) || !dev) return false;
            ReleaseAll11();
            s11.sc = sc; s11.dev = dev;
            dev->GetImmediateContext(&s11.ctx);
            s11.ctx->QueryInterface(__uuidof(ID3D11DeviceContext1), (void**)&s11.ctx1);
            ID3D11Device1* dev1 = nullptr;
            if (!g_injected && s11.ctx1 && SUCCEEDED(dev->QueryInterface(__uuidof(ID3D11Device1), (void**)&dev1)))   // beside Geo-11 in hook mode: none (its intercepted calls fault on it)
            {
                D3D_FEATURE_LEVEL fl = dev->GetFeatureLevel(), chosen;
                UINT flags = (dev->GetCreationFlags() & D3D11_CREATE_DEVICE_SINGLETHREADED) ? D3D11_1_CREATE_DEVICE_CONTEXT_STATE_SINGLETHREADED : 0;
                dev1->CreateDeviceContextState(flags, &fl, 1, D3D11_SDK_VERSION, __uuidof(ID3D11Device), &chosen, &s11.state);
                dev1->Release();
            }
            DXGI_SWAP_CHAIN_DESC d{}; sc->GetDesc(&d); s11.hwnd = d.OutputWindow;
            Log("Direct3D 11 swap chain: weaving %s", s11.state ? "in its own context state" : g_injected ? "without its own context state (loaded into the game beside Geo-11)" : "(no context state: bindings reset after weaving)");
        }

        g_stage = "getting the back buffer";
        ID3D11Texture2D* bb = nullptr;
        if (FAILED(sc->GetBuffer(0, __uuidof(ID3D11Texture2D), (void**)&bb)) || !bb) return true;
        D3D11_TEXTURE2D_DESC bd; bb->GetDesc(&bd);
        if ((bd.Width != s11.w || bd.Height != s11.h || bd.Format != s11.fmt || !s11.input) && !CreateInput11(bd)) { bb->Release(); StatusFrame(11, false, bd.Width, bd.Height, bd.Format); return true; }
        if (s11.rtvFor != bb)
        {
            SafeRelease(s11.rtv);
            D3D11_RENDER_TARGET_VIEW_DESC r{}; r.Format = ViewFormatOf(bd.Format);
            r.ViewDimension = bd.SampleDesc.Count > 1 ? D3D11_RTV_DIMENSION_TEXTURE2DMS : D3D11_RTV_DIMENSION_TEXTURE2D;
            if (SUCCEEDED(s11.dev->CreateRenderTargetView(bb, &r, &s11.rtv))) s11.rtvFor = bb;
        }

        g_stage = "creating the SR weaver";
        // weaver: once the SR service is connected
        if (!s11.weaver && !s11.failed && SrContext() && SrCreateDX11())
        {
            int rc = CreateWeaver11(s11.ctx, s11.hwnd, &s11.weaver);
            if (rc != 0 || !s11.weaver) { s11.weaver = nullptr; s11.failed = true; Log("D3D11 weaver could not be created (code %d)", rc); }
            else if (SrFinishInit()) Log("weaving started (Direct3D 11, %ux%u)", bd.Width, bd.Height);
        }

        FrameMode m = CurrentMode();
        bool weaving = s11.weaver && s11.rtv && !s11.failed;
        if (weaving)
        {
            ID3D11Resource* src = bb;
            bool ok = !Fault11(0, TryCopy11(src, m));
            if (ok && s11.latency != g_set.latencyFrames) { ok = !Fault11(1, TryStep(1, s11.weaver, nullptr, false)); s11.latency = g_set.latencyFrames; }
            if (ok && !s11.inputSet) { ok = !Fault11(2, TryStep(2, s11.weaver, nullptr, false)); s11.inputSet = ok; }
            if (ok)
            {
                ID3DDeviceContextState* prev = nullptr;
                ok = !Fault11(6, TryBind11(true, bd.Width, bd.Height, &prev));
                if (ok) ok = !Fault11(3, TryStep(3, s11.weaver, nullptr, false));
                // always back to the game's state, also after a fault (else the game renders on in ours and fails);
                // our state must not keep the back buffer bound (ResizeBuffers fails while anything references it)
                Fault11(7, TryBind11(false, 0, 0, &prev));
            }
            if (ok) ok = !Fault11(4, TryStep(4, nullptr, nullptr, m.weave3D && g_set.lens));
            if (ok) Fault11(5, TryStep(5, nullptr, s11.dev, false));
            weaving = ok;
        }
        g_stage = "frame status";
        bb->Release();
        StatusFrame(11, weaving, bd.Width, bd.Height, bd.Format);
        return true;
    }
}
