// LeiaSR runtime access for the layer: loads the runtime the Samsung Odyssey 3D Hub installs, connects to the SR service
// on a worker thread (it can take seconds and must never stall the game's frames), owns the switchable lens hint.
#include "Layer.h"
#include <thread>

namespace layer
{
    static std::atomic<int> s_state{ (int)SrState::Idle };
    static std::atomic<void*> s_context{ nullptr };
    static sr::CreateContextFn s_createContext = nullptr;
    static sr::ContextMemberFn s_initialize = nullptr;
    static sr::CreateDX11WeaverFn s_dx11 = nullptr;
    static sr::CreateDX12WeaverFn s_dx12 = nullptr;
    static sr::CreateLensHintFn s_lensCreate = nullptr;
    static sr::LensHint* s_lens = nullptr;
    static bool s_initialized = false, s_lensOn = false, s_lensKnown = false;

    SrState SrStateNow() { return (SrState)s_state.load(); }
    void* SrContext() { return s_context.load(); }
    sr::CreateDX11WeaverFn SrCreateDX11() { return s_dx11; }
    sr::CreateDX12WeaverFn SrCreateDX12() { return s_dx12; }
    bool SrLensOn() { return s_lensOn; }

    static HMODULE LoadSr(const wchar_t* name)
    {
        // the Hub starts the game with the runtime folder on PATH; the default install folder is the fallback
        HMODULE m = LoadLibraryW(name);
        if (!m)
        {
            wchar_t pf[MAX_PATH]; DWORD n = GetEnvironmentVariableW(L"ProgramW6432", pf, MAX_PATH);
            if (!n) n = GetEnvironmentVariableW(L"ProgramFiles", pf, MAX_PATH);
            std::wstring dir = std::wstring(n ? pf : L"C:\\Program Files") + L"\\LeiaSR\\Platform\\bin\\";
            m = LoadLibraryExW((dir + name).c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
        }
        return m;
    }

    static bool LoadApi()
    {
        HMODULE core = LoadSr(L"SimulatedRealityCore.dll");
        HMODULE dx = LoadSr(L"SimulatedRealityDirectX.dll");
        HMODULE disp = LoadSr(L"SimulatedRealityDisplays.dll");
        if (!core || !dx) { Log("LeiaSR runtime not found (SimulatedRealityCore/DirectX.dll): install the Samsung Odyssey 3D Hub"); return false; }
        s_createContext = (sr::CreateContextFn)GetProcAddress(core, "?create@SRContext@SR@@SAPEAV12@W4NetworkMode@12@@Z");
        s_initialize = (sr::ContextMemberFn)GetProcAddress(core, "?initialize@SRContext@SR@@QEAAXXZ");
        s_dx11 = (sr::CreateDX11WeaverFn)GetProcAddress(dx, "?CreateDX11Weaver@SR@@YA?AW4WeaverErrorCode@@PEAVSRContext@1@PEAUID3D11DeviceContext@@PEAUHWND__@@PEAPEAVIDX11Weaver1@1@@Z");
        s_dx12 = (sr::CreateDX12WeaverFn)GetProcAddress(dx, "?CreateDX12Weaver@SR@@YA?AW4WeaverErrorCode@@PEAVSRContext@1@PEAUID3D12Device@@PEAUHWND__@@PEAPEAVIDX12Weaver1@1@@Z");
        if (disp) s_lensCreate = (sr::CreateLensHintFn)GetProcAddress(disp, "?create@SwitchableLensHint@SR@@SAPEAV12@AEAVSRContext@2@@Z");
        if (!s_createContext || !s_initialize || (!s_dx11 && !s_dx12)) { Log("LeiaSR runtime: entry points missing (unexpected runtime version)"); return false; }
        if (!s_lensCreate) Log("LeiaSR runtime: no switchable lens control (the lens follows the SR service)");
        return true;
    }

    static void* TryCreateContext()
    {
        __try { return s_createContext(sr::NonBlockingClientMode); }   // throws while the SR service is not reachable
        __except (EXCEPTION_EXECUTE_HANDLER) { return nullptr; }
    }

    void SrStart()
    {
        if (s_state.load() != (int)SrState::Idle) return;
        s_state = (int)SrState::Connecting;
        std::thread([]
        {
            if (!LoadApi()) { s_state = (int)SrState::Missing; return; }
            ULONGLONG start = GetTickCount64();
            int tries = 0;
            for (;;)
            {
                void* c = TryCreateContext();
                if (c) { s_context = c; s_state = (int)SrState::Ready; Log("connected to the SR service after %.1f s", (GetTickCount64() - start) / 1000.0); return; }
                if (tries++ == 0) Log("waiting for the SR service (SRService.exe) …");
                // keep trying: the service may start after the game; slower after the first minute
                Sleep(GetTickCount64() - start < 60000 ? 500 : 5000);
            }
        }).detach();
    }

    bool SrFinishInit()
    {
        void* c = SrContext();
        if (!c) return false;
        if (s_initialized) return true;
        __try
        {
            if (s_lensCreate && !s_lens) s_lens = s_lensCreate(c);
            s_initialize(c);
            s_initialized = true;
        }
        __except (EXCEPTION_EXECUTE_HANDLER) { Log("SRContext::initialize failed (0x%08lx)", GetExceptionCode()); s_state = (int)SrState::Failed; return false; }
        Log("SR context initialized%s", s_lens ? " (lens control available)" : "");
        return true;
    }

    void SrSetLens(bool on)
    {
        if (!s_lens || (s_lensKnown && on == s_lensOn)) return;
        __try { if (on) s_lens->enable(); else s_lens->disable(); }
        __except (EXCEPTION_EXECUTE_HANDLER) { Log("lens switch failed"); s_lens = nullptr; return; }
        s_lensOn = on; s_lensKnown = true;
        Log("lens %s", on ? "3D" : "2D");
    }
}
