// Direct3D 12: the same as Direct3D 11, recorded into the layer's own command list and executed on the game's queue
// (the queue the swap chain was created with) right before Present.
#include "Layer.h"
#include <vector>
#include <mutex>

namespace layer
{
    template <class T> static void SafeRelease(T*& p) { if (p) { p->Release(); p = nullptr; } }

    // swap chain -> the command queue it presents on (captured at creation)
    struct QueueEntry { IDXGISwapChain* sc; ID3D12CommandQueue* queue; };
    static std::vector<QueueEntry> s_queues;
    static std::mutex s_queueLock;

    void RememberQueue(IDXGISwapChain* sc, IUnknown* deviceOrQueue)
    {
        ID3D12CommandQueue* q = nullptr;
        if (!deviceOrQueue || FAILED(deviceOrQueue->QueryInterface(__uuidof(ID3D12CommandQueue), (void**)&q)) || !q) return;
        std::lock_guard<std::mutex> g(s_queueLock);
        for (auto& e : s_queues) if (e.sc == sc) { SafeRelease(e.queue); e.queue = q; return; }
        s_queues.push_back({ sc, q });
    }

    static ID3D12CommandQueue* QueueOf(IDXGISwapChain* sc)
    {
        std::lock_guard<std::mutex> g(s_queueLock);
        for (auto& e : s_queues) if (e.sc == sc) return e.queue;
        return nullptr;
    }

    struct Dx12
    {
        IDXGISwapChain* sc = nullptr;
        IDXGISwapChain3* sc3 = nullptr;
        ID3D12Device* dev = nullptr;
        ID3D12CommandQueue* queue = nullptr;        // borrowed from s_queues
        std::vector<ID3D12CommandAllocator*> alloc;
        std::vector<UINT64> allocFence;
        ID3D12GraphicsCommandList* list = nullptr;
        ID3D12Fence* fence = nullptr;
        UINT64 fenceValue = 0;
        HANDLE event = nullptr;
        ID3D12DescriptorHeap* rtvHeap = nullptr;
        UINT rtvStride = 0, slots = 0;
        ID3D12Resource* input = nullptr;
        UINT w = 0, h = 0; DXGI_FORMAT fmt = DXGI_FORMAT_UNKNOWN;
        sr::IDX12Weaver1* weaver = nullptr;
        bool inputSet = false, failed = false;
        int latency = -1;
        HWND hwnd = nullptr;
        UINT frame = 0;
    };
    static Dx12 s12;

    static void WaitIdle12()
    {
        if (!s12.queue || !s12.fence) return;
        UINT64 v = ++s12.fenceValue;
        if (SUCCEEDED(s12.queue->Signal(s12.fence, v)) && s12.fence->GetCompletedValue() < v)
        {
            s12.fence->SetEventOnCompletion(v, s12.event);
            WaitForSingleObject(s12.event, 2000);
        }
    }

    static void DestroyWeaver12(sr::IDX12Weaver1* w) { __try { w->destroy(); } __except (EXCEPTION_EXECUTE_HANDLER) {} }
    static int CreateWeaver12(ID3D12Device* dev, HWND hwnd, sr::IDX12Weaver1** out)
    {
        __try { return SrCreateDX12()(SrContext(), dev, hwnd, out); }
        __except (EXCEPTION_EXECUTE_HANDLER) { return -2; }
    }

    static void ReleaseAll12()
    {
        WaitIdle12();
        if (s12.weaver) { DestroyWeaver12(s12.weaver); s12.weaver = nullptr; }
        SafeRelease(s12.input); SafeRelease(s12.rtvHeap); SafeRelease(s12.list); SafeRelease(s12.fence);
        for (auto*& a : s12.alloc) SafeRelease(a);
        if (s12.event) CloseHandle(s12.event);
        SafeRelease(s12.sc3); SafeRelease(s12.dev);
        s12 = Dx12{};
    }

    void Release12(IDXGISwapChain* sc) { if (sc == s12.sc) WaitIdle12(); }   // the layer keeps no back-buffer references

    void ForgetSwapChain(IDXGISwapChain* sc)
    {
        if (sc == s12.sc) ReleaseAll12();
        Release11(sc);
    }

    static D3D12_RESOURCE_BARRIER Transition(ID3D12Resource* r, D3D12_RESOURCE_STATES from, D3D12_RESOURCE_STATES to)
    {
        D3D12_RESOURCE_BARRIER b{};
        b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        b.Transition.pResource = r; b.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
        b.Transition.StateBefore = from; b.Transition.StateAfter = to;
        return b;
    }

    static bool Setup12(IDXGISwapChain* sc, ID3D12Device* dev)
    {
        s12.sc = sc; s12.dev = dev;
        s12.queue = QueueOf(sc);
        if (!s12.queue) { Log("Direct3D 12 swap chain without a known command queue (created before the layer): not woven"); return false; }
        if (FAILED(sc->QueryInterface(__uuidof(IDXGISwapChain3), (void**)&s12.sc3))) return false;
        DXGI_SWAP_CHAIN_DESC d{}; sc->GetDesc(&d);
        s12.hwnd = d.OutputWindow;
        s12.slots = d.BufferCount < 2 ? 2 : d.BufferCount;
        s12.alloc.assign(s12.slots, nullptr); s12.allocFence.assign(s12.slots, 0);
        for (auto*& a : s12.alloc)
            if (FAILED(dev->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, __uuidof(ID3D12CommandAllocator), (void**)&a))) return false;
        if (FAILED(dev->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, s12.alloc[0], nullptr, __uuidof(ID3D12GraphicsCommandList), (void**)&s12.list))) return false;
        s12.list->Close();
        if (FAILED(dev->CreateFence(0, D3D12_FENCE_FLAG_NONE, __uuidof(ID3D12Fence), (void**)&s12.fence))) return false;
        s12.event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        D3D12_DESCRIPTOR_HEAP_DESC hd{}; hd.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV; hd.NumDescriptors = 1;
        if (FAILED(dev->CreateDescriptorHeap(&hd, __uuidof(ID3D12DescriptorHeap), (void**)&s12.rtvHeap))) return false;
        s12.rtvStride = dev->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
        Log("Direct3D 12 swap chain: %u buffers, weaving on the game's queue", s12.slots);
        return true;
    }

    static bool CreateInput12(const D3D12_RESOURCE_DESC& bd)
    {
        WaitIdle12();
        SafeRelease(s12.input);
        D3D12_HEAP_PROPERTIES hp{}; hp.Type = D3D12_HEAP_TYPE_DEFAULT;
        D3D12_RESOURCE_DESC d{};
        d.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D; d.Width = bd.Width; d.Height = bd.Height; d.DepthOrArraySize = 1; d.MipLevels = 1;
        d.Format = TypelessOf(bd.Format) == bd.Format ? bd.Format : ViewFormatOf(bd.Format); d.SampleDesc.Count = 1;
        if (FAILED(s12.dev->CreateCommittedResource(&hp, D3D12_HEAP_FLAG_NONE, &d, D3D12_RESOURCE_STATE_COMMON, nullptr, __uuidof(ID3D12Resource), (void**)&s12.input))) return false;
        s12.w = (UINT)bd.Width; s12.h = bd.Height; s12.fmt = bd.Format; s12.inputSet = false;
        Log("D3D12 input %ux%u (views %ux%u), format %d", s12.w, s12.h, s12.w / 2, s12.h, (int)bd.Format);
        return true;
    }

    static void CopyViews12(ID3D12Resource* bb, FrameMode m)
    {
        UINT half = s12.w / 2;
        if (m.weave3D && !m.swap) { s12.list->CopyResource(s12.input, bb); return; }
        D3D12_TEXTURE_COPY_LOCATION dst{}, src{};
        dst.pResource = s12.input; dst.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX; dst.SubresourceIndex = 0;
        src.pResource = bb; src.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX; src.SubresourceIndex = 0;
        D3D12_BOX left{ 0, 0, 0, half, s12.h, 1 }, right{ half, 0, 0, half * 2, s12.h, 1 };
        if (!m.weave3D) { s12.list->CopyTextureRegion(&dst, 0, 0, 0, &src, &left); s12.list->CopyTextureRegion(&dst, half, 0, 0, &src, &left); }
        else { s12.list->CopyTextureRegion(&dst, 0, 0, 0, &src, &right); s12.list->CopyTextureRegion(&dst, half, 0, 0, &src, &left); }
    }

    bool Weave12(IDXGISwapChain* sc)
    {
        if (sc != s12.sc)
        {
            ID3D12Device* dev = nullptr;
            if (FAILED(sc->GetDevice(__uuidof(ID3D12Device), (void**)&dev)) || !dev) return false;
            ReleaseAll12();
            if (!Setup12(sc, dev)) { s12.failed = true; }
        }
        if (s12.failed || !s12.sc3) { StatusFrame(12, false, 0, 0, DXGI_FORMAT_UNKNOWN); return true; }

        UINT idx = s12.sc3->GetCurrentBackBufferIndex();
        ID3D12Resource* bb = nullptr;
        if (FAILED(s12.sc3->GetBuffer(idx, __uuidof(ID3D12Resource), (void**)&bb)) || !bb) return true;
        D3D12_RESOURCE_DESC bd = bb->GetDesc();
        if (bd.SampleDesc.Count > 1) { bb->Release(); StatusFrame(12, false, (UINT)bd.Width, bd.Height, bd.Format); return true; }
        if (((UINT)bd.Width != s12.w || bd.Height != s12.h || bd.Format != s12.fmt || !s12.input) && !CreateInput12(bd)) { bb->Release(); return true; }

        if (!s12.weaver && SrContext() && SrCreateDX12())
        {
            int rc = CreateWeaver12(s12.dev, s12.hwnd, &s12.weaver);
            if (rc != 0 || !s12.weaver) { s12.weaver = nullptr; s12.failed = true; Log("D3D12 weaver could not be created (code %d)", rc); }
            else
            {
                s12.weaver->setOutputFormat(ViewFormatOf(bd.Format));
                if (SrFinishInit()) Log("weaving started (Direct3D 12, %ux%u)", s12.w, s12.h);
            }
        }

        FrameMode m = CurrentMode();
        bool weaving = s12.weaver != nullptr;
        if (weaving)
        {
            UINT slot = s12.frame++ % s12.slots;
            if (s12.fence->GetCompletedValue() < s12.allocFence[slot])
            {
                s12.fence->SetEventOnCompletion(s12.allocFence[slot], s12.event);
                WaitForSingleObject(s12.event, 1000);
            }
            s12.alloc[slot]->Reset();
            s12.list->Reset(s12.alloc[slot], nullptr);

            D3D12_RESOURCE_BARRIER pre[2] = {
                Transition(bb, D3D12_RESOURCE_STATE_PRESENT, D3D12_RESOURCE_STATE_COPY_SOURCE),
                Transition(s12.input, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_DEST) };
            s12.list->ResourceBarrier(2, pre);
            CopyViews12(bb, m);
            D3D12_RESOURCE_BARRIER mid[2] = {
                Transition(bb, D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_RENDER_TARGET),
                Transition(s12.input, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COMMON) };
            s12.list->ResourceBarrier(2, mid);

            D3D12_CPU_DESCRIPTOR_HANDLE rtv = s12.rtvHeap->GetCPUDescriptorHandleForHeapStart();
            D3D12_RENDER_TARGET_VIEW_DESC rd{}; rd.Format = ViewFormatOf(bd.Format); rd.ViewDimension = D3D12_RTV_DIMENSION_TEXTURE2D;
            s12.dev->CreateRenderTargetView(bb, &rd, rtv);
            s12.list->OMSetRenderTargets(1, &rtv, FALSE, nullptr);
            D3D12_VIEWPORT vp{ 0, 0, (float)bd.Width, (float)bd.Height, 0, 1 };
            D3D12_RECT sci{ 0, 0, (LONG)bd.Width, (LONG)bd.Height };
            s12.list->RSSetViewports(1, &vp);
            s12.list->RSSetScissorRects(1, &sci);

            if (s12.latency != g_set.latencyFrames) { s12.weaver->setLatencyInFrames((uint64_t)g_set.latencyFrames); s12.latency = g_set.latencyFrames; }
            if (!s12.inputSet) { s12.weaver->setInputViewTexture(s12.input, (int)(s12.w / 2), (int)s12.h, ViewFormatOf(s12.fmt)); s12.inputSet = true; }
            s12.weaver->setCommandList(s12.list);
            s12.weaver->setViewport(vp);
            s12.weaver->setScissorRect(sci);
            s12.weaver->weave();

            D3D12_RESOURCE_BARRIER post = Transition(bb, D3D12_RESOURCE_STATE_RENDER_TARGET, D3D12_RESOURCE_STATE_PRESENT);
            s12.list->ResourceBarrier(1, &post);
            s12.list->Close();
            ID3D12CommandList* lists[] = { s12.list };
            s12.queue->ExecuteCommandLists(1, lists);
            s12.queue->Signal(s12.fence, ++s12.fenceValue);
            s12.allocFence[slot] = s12.fenceValue;
            SrSetLens(m.weave3D && g_set.lens);
            Geo11Frame(nullptr);
        }
        bb->Release();
        StatusFrame(12, weaving, s12.w, s12.h, s12.fmt);
        return true;
    }
}
