// OdySee in-game layer
//
// A dxgi.dll proxy that weaves a game's own swap chain for SR displays (Samsung Odyssey 3D) in the game, the way a
// shader mod (ReShade) sits in the game: it is loaded from the game folder, forwards everything to the system dxgi.dll
// and adds a step to Present. No injection, no code patching of the game.
//
//   game / Geo-11 / ReShade  ->  Present on the real DXGI swap chain  ->  [layer: side-by-side frame -> SR weaver]  ->  screen
//
// The layer hooks the methods of the *real* DXGI factory and swap chain classes (their shared method tables), so it
// always runs last: after Geo-11 has composed its left|right frame and after ReShade's effects, whichever API wrapper
// sits in between. Direct3D 11 and 12 swap chains are woven (Weave11.cpp, Weave12.cpp).
//
// Settings come from %LOCALAPPDATA%\OdySee\games\<exe>.layer.ini (the game's saved defaults) and OdySeeLayer.ini next
// to the dll (placed by the Hub: chain, ReShade effects). While the game runs the Hub changes them live through shared
// memory (LayerShared.h); its in-game settings panel opens with a user-defined hotkey.
#include "Layer.h"
#include <cstdio>
#include <share.h>
#include <cstdarg>
#include <vector>
#include <algorithm>
#include <intrin.h>
#include <mutex>

namespace layer
{
    HMODULE g_module = nullptr;
    Settings g_set;
    OslShared* g_shared = nullptr;
    std::wstring g_dir, g_exeName;
    bool g_injected = false;
    const char* volatile g_stage = "";

    static HMODULE s_sysDxgi = nullptr, s_next = nullptr;
    static bool s_chained = false;
    static FILE* s_log = nullptr;
    static std::mutex s_logLock;
    static std::wstring s_userIni, s_localIni;
    static int s_appliedSeq = -1, s_appliedSave = 0;

    // ------------------------------------------------------------------ log
    void Log(const char* fmt, ...)
    {
        if (!g_set.log || !s_log) return;
        std::lock_guard<std::mutex> g(s_logLock);
        SYSTEMTIME t; GetLocalTime(&t);
        fprintf(s_log, "%02d:%02d:%02d.%03d ", t.wHour, t.wMinute, t.wSecond, t.wMilliseconds);
        va_list a; va_start(a, fmt); vfprintf(s_log, fmt, a); va_end(a);
        fputc('\n', s_log); fflush(s_log);
    }

    // ------------------------------------------------------------------ settings
    static int IniInt(const std::wstring& file, const wchar_t* key, int def) { return (int)GetPrivateProfileIntW(L"Layer", key, def, file.c_str()); }
    static float IniFloat(const std::wstring& file, const wchar_t* key, float def)
    {
        wchar_t b[64]; GetPrivateProfileStringW(L"Layer", key, L"", b, 64, file.c_str());
        return b[0] ? (float)_wtof(b) : def;
    }
    static std::wstring IniStr(const std::wstring& file, const wchar_t* key)
    {
        wchar_t b[1024]; GetPrivateProfileStringW(L"Layer", key, L"", b, 1024, file.c_str()); return b;
    }
    static void ReadDisplaySettings(const std::wstring& f)
    {
        if (GetFileAttributesW(f.c_str()) == INVALID_FILE_ATTRIBUTES) return;
        g_set.enable3D = IniInt(f, L"enable3d", g_set.enable3D);
        g_set.swapEyes = IniInt(f, L"swap_eyes", g_set.swapEyes);
        g_set.lens = IniInt(f, L"lens", g_set.lens);
        g_set.latencyFrames = IniInt(f, L"latency_frames", g_set.latencyFrames);
        g_set.separation = IniFloat(f, L"separation", g_set.separation);
        g_set.convergence = IniFloat(f, L"convergence", g_set.convergence);
        g_set.reshadeEffects = IniInt(f, L"reshade_effects", g_set.reshadeEffects);
    }

    static void LoadSettings()
    {
        s_localIni = g_dir + L"OdySeeLayer.ini";
        g_set.log = IniInt(s_localIni, L"log", 1);
        g_set.weave = IniInt(s_localIni, L"weave", 1);
        g_set.blockD3D12 = IniInt(s_localIni, L"block_d3d12", 1);
        g_set.chain = IniStr(s_localIni, L"chain");
        auto fx = IniStr(s_localIni, L"reshade_effect_files");
        char fxa[1024] = {}; WideCharToMultiByte(CP_UTF8, 0, fx.c_str(), -1, fxa, sizeof(fxa), nullptr, nullptr);
        g_set.reshadeEffectFiles = fxa;
        ReadDisplaySettings(s_localIni);       // the Hub's defaults for this launch
        wchar_t la[MAX_PATH]; DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", la, MAX_PATH);
        if (n > 0 && n < MAX_PATH)
        {
            std::wstring dir = std::wstring(la) + L"\\OdySee\\games";
            CreateDirectoryW((std::wstring(la) + L"\\OdySee").c_str(), nullptr);
            CreateDirectoryW(dir.c_str(), nullptr);
            std::wstring base = g_exeName.substr(0, g_exeName.find_last_of(L'.'));
            s_userIni = dir + L"\\" + base + L".layer.ini";
            ReadDisplaySettings(s_userIni);    // what the user saved for this game wins
        }
    }

    void SaveDefaults()
    {
        if (s_userIni.empty()) return;
        auto put = [](const wchar_t* k, const std::wstring& v) { WritePrivateProfileStringW(L"Layer", k, v.c_str(), s_userIni.c_str()); };
        put(L"enable3d", std::to_wstring(g_set.enable3D));
        put(L"swap_eyes", std::to_wstring(g_set.swapEyes));
        put(L"lens", std::to_wstring(g_set.lens));
        put(L"latency_frames", std::to_wstring(g_set.latencyFrames));
        wchar_t b[32];
        swprintf_s(b, L"%.3f", g_set.separation); put(L"separation", b);
        swprintf_s(b, L"%.4f", g_set.convergence); put(L"convergence", b);
        put(L"reshade_effects", std::to_wstring(g_set.reshadeEffects));
        Log("settings saved as the game's defaults (%ls)", s_userIni.c_str());
    }

    // ------------------------------------------------------------------ shared memory with the Hub
    static void CreateShared()
    {
        wchar_t name[64]; swprintf_s(name, L"Local\\OdySeeLayer_%lu", GetCurrentProcessId());
        HANDLE h = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(OslShared), name);
        if (!h) { Log("shared memory not available (%lu): the Hub cannot change settings live", GetLastError()); return; }
        g_shared = static_cast<OslShared*>(MapViewOfFile(h, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(OslShared)));
        if (!g_shared) return;
        ZeroMemory(g_shared, sizeof(OslShared));
        g_shared->magic = OSL_MAGIC; g_shared->version = OSL_VERSION; g_shared->size = sizeof(OslShared);
        g_shared->layerPid = GetCurrentProcessId();
        auto& c = g_shared->control;
        c.enable3D = g_set.enable3D; c.swapEyes = g_set.swapEyes; c.lens = g_set.lens; c.latencyFrames = g_set.latencyFrames;
        c.separation = g_set.separation; c.convergence = g_set.convergence; c.reshadeEffects = g_set.reshadeEffects;
        s_appliedSeq = c.seq;
        WideCharToMultiByte(CP_UTF8, 0, g_exeName.c_str(), -1, g_shared->status.exeName, sizeof(g_shared->status.exeName), nullptr, nullptr);
    }

    // Hub -> layer, once per frame
    static void ControlFrame()
    {
        if (!g_shared) return;
        auto& c = g_shared->control;
        int seq = c.seq;
        if (seq != s_appliedSeq)
        {
            s_appliedSeq = seq;
            if (c.enable3D != g_set.enable3D) Log("3D %s", c.enable3D ? "on" : "off (flat)");
            if (c.swapEyes != g_set.swapEyes) Log("eyes %s", c.swapEyes ? "swapped" : "normal");
            g_set.enable3D = c.enable3D; g_set.swapEyes = c.swapEyes; g_set.lens = c.lens;
            g_set.latencyFrames = c.latencyFrames < 0 ? 0 : c.latencyFrames > 4 ? 4 : c.latencyFrames;
            g_set.separation = c.separation; g_set.convergence = c.convergence; g_set.reshadeEffects = c.reshadeEffects;
        }
        if (c.saveSeq != s_appliedSave) { s_appliedSave = c.saveSeq; SaveDefaults(); ReShadeSave(); }
    }

    FrameMode CurrentMode() { return FrameMode{ g_set.enable3D != 0, g_set.swapEyes != 0 }; }

    void StatusFrame(int api, bool weaving, UINT w, UINT h, DXGI_FORMAT fmt)
    {
        static ULONGLONG last = 0, frames = 0;
        frames++;
        ULONGLONG now = GetTickCount64();
        if (!g_shared || now - last < 250) return;
        auto& s = g_shared->status;
        s.fps = last ? frames * 1000.f / (float)(now - last) : 0.f;
        frames = 0; last = now;
        s.api = api; s.weaving = weaving ? 1 : 0; s.srState = (int)SrStateNow();
        s.width = (int)w; s.height = (int)h; s.format = (int)fmt; s.lensOn = SrLensOn() ? 1 : 0;
        s.seq++;
    }

    // ------------------------------------------------------------------ formats
    DXGI_FORMAT TypelessOf(DXGI_FORMAT f)
    {
        switch (f)
        {
        case DXGI_FORMAT_R8G8B8A8_UNORM: case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB: case DXGI_FORMAT_R8G8B8A8_TYPELESS: return DXGI_FORMAT_R8G8B8A8_TYPELESS;
        case DXGI_FORMAT_B8G8R8A8_UNORM: case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB: case DXGI_FORMAT_B8G8R8A8_TYPELESS: return DXGI_FORMAT_B8G8R8A8_TYPELESS;
        case DXGI_FORMAT_B8G8R8X8_UNORM: case DXGI_FORMAT_B8G8R8X8_UNORM_SRGB: case DXGI_FORMAT_B8G8R8X8_TYPELESS: return DXGI_FORMAT_B8G8R8X8_TYPELESS;
        case DXGI_FORMAT_R10G10B10A2_UNORM: case DXGI_FORMAT_R10G10B10A2_TYPELESS: return DXGI_FORMAT_R10G10B10A2_TYPELESS;
        case DXGI_FORMAT_R16G16B16A16_FLOAT: case DXGI_FORMAT_R16G16B16A16_TYPELESS: return DXGI_FORMAT_R16G16B16A16_TYPELESS;
        default: return f;
        }
    }
    DXGI_FORMAT ViewFormatOf(DXGI_FORMAT f)
    {
        switch (TypelessOf(f))
        {
        case DXGI_FORMAT_R8G8B8A8_TYPELESS: return DXGI_FORMAT_R8G8B8A8_UNORM;
        case DXGI_FORMAT_B8G8R8A8_TYPELESS: return DXGI_FORMAT_B8G8R8A8_UNORM;
        case DXGI_FORMAT_B8G8R8X8_TYPELESS: return DXGI_FORMAT_B8G8R8X8_UNORM;
        case DXGI_FORMAT_R10G10B10A2_TYPELESS: return DXGI_FORMAT_R10G10B10A2_UNORM;
        case DXGI_FORMAT_R16G16B16A16_TYPELESS: return DXGI_FORMAT_R16G16B16A16_FLOAT;
        default: return f;
        }
    }

    // ------------------------------------------------------------------ method-table hooks
    // The real DXGI classes share one method table per class, so patching a slot once covers every object of the class,
    // including the ones an API wrapper (Geo-11, ReShade) creates internally. The original is kept per table.
    struct Patch { void** table; int slot; void* original; };
    static std::vector<Patch> s_patches;
    static SRWLOCK s_patchLock = SRWLOCK_INIT;

    static void* Original(void* obj, int slot)
    {
        void** table = *static_cast<void***>(obj);
        AcquireSRWLockShared(&s_patchLock);
        void* r = nullptr;
        for (auto& p : s_patches) if (p.table == table && p.slot == slot) { r = p.original; break; }
        ReleaseSRWLockShared(&s_patchLock);
        return r;
    }

    static void PatchSlot(void* obj, int slot, void* hook)
    {
        void** table = *static_cast<void***>(obj);
        AcquireSRWLockExclusive(&s_patchLock);
        bool known = false;
        for (auto& p : s_patches) if (p.table == table && p.slot == slot) { known = true; break; }
        if (!known && table[slot] != hook)
        {
            DWORD old;
            if (VirtualProtect(&table[slot], sizeof(void*), PAGE_EXECUTE_READWRITE, &old))
            {
                s_patches.push_back({ table, slot, table[slot] });
                table[slot] = hook;
                VirtualProtect(&table[slot], sizeof(void*), old, &old);
                FlushInstructionCache(GetCurrentProcess(), &table[slot], sizeof(void*));
            }
        }
        ReleaseSRWLockExclusive(&s_patchLock);
    }

    // slots: IDXGIFactory 10 CreateSwapChain; IDXGIFactory2 15 ForHwnd, 16 ForCoreWindow, 24 ForComposition
    //        IDXGISwapChain 8 Present, 13 ResizeBuffers; IDXGISwapChain1 22 Present1; IDXGISwapChain3 39 ResizeBuffers1
    using PresentFn = HRESULT(STDMETHODCALLTYPE*)(IDXGISwapChain*, UINT, UINT);
    using Present1Fn = HRESULT(STDMETHODCALLTYPE*)(IDXGISwapChain1*, UINT, UINT, const DXGI_PRESENT_PARAMETERS*);
    using ResizeBuffersFn = HRESULT(STDMETHODCALLTYPE*)(IDXGISwapChain*, UINT, UINT, UINT, DXGI_FORMAT, UINT);
    using ResizeBuffers1Fn = HRESULT(STDMETHODCALLTYPE*)(IDXGISwapChain3*, UINT, UINT, UINT, DXGI_FORMAT, UINT, const UINT*, IUnknown* const*);
    using CreateSwapChainFn = HRESULT(STDMETHODCALLTYPE*)(IDXGIFactory*, IUnknown*, DXGI_SWAP_CHAIN_DESC*, IDXGISwapChain**);
    using ForHwndFn = HRESULT(STDMETHODCALLTYPE*)(IDXGIFactory2*, IUnknown*, HWND, const DXGI_SWAP_CHAIN_DESC1*, const DXGI_SWAP_CHAIN_FULLSCREEN_DESC*, IDXGIOutput*, IDXGISwapChain1**);
    using ForCoreWindowFn = HRESULT(STDMETHODCALLTYPE*)(IDXGIFactory2*, IUnknown*, IUnknown*, const DXGI_SWAP_CHAIN_DESC1*, IDXGIOutput*, IDXGISwapChain1**);
    using ForCompositionFn = HRESULT(STDMETHODCALLTYPE*)(IDXGIFactory2*, IUnknown*, const DXGI_SWAP_CHAIN_DESC1*, IDXGIOutput*, IDXGISwapChain1**);

    static thread_local int t_inPresent = 0;
    static IDXGISwapChain* s_main = nullptr;
    static ULONGLONG s_mainLast = 0;

    // The game's main swap chain: the one that presents a big visible window. Small helper windows (launchers, embedded
    // browsers) are left alone.
    static bool IsMain(IDXGISwapChain* sc)
    {
        ULONGLONG now = GetTickCount64();
        if (sc == s_main) { s_mainLast = now; return true; }
        if (s_main && now - s_mainLast < 500) return false;
        DXGI_SWAP_CHAIN_DESC d{};
        if (FAILED(sc->GetDesc(&d)) || d.BufferDesc.Width < 640 || d.BufferDesc.Height < 360) return false;
        if (d.OutputWindow && !IsWindowVisible(d.OutputWindow)) return false;
        if (s_main) ForgetSwapChain(s_main);
        s_main = sc; s_mainLast = now;
        Log("main swap chain %p: %ux%u format %d, window %p", (void*)sc, d.BufferDesc.Width, d.BufferDesc.Height, (int)d.BufferDesc.Format, (void*)d.OutputWindow);
        SrStart();
        return true;
    }

    static void FrameWork(IDXGISwapChain* sc)
    {
        if (!g_set.weave) return;   // only here to keep Direct3D 12 out (GTA V beside the SpatialLabs geo-11, which weaves itself)
        g_stage = "settings from the Hub"; ControlFrame();
        g_stage = "choosing the main swap chain"; if (!IsMain(sc)) return;
        g_stage = "weaving"; if (!Weave11(sc)) { g_stage = "weaving (Direct3D 12)"; Weave12(sc); }
        g_stage = "ReShade"; ReShadeFrame();
        g_stage = "";
    }

    static void SafeFrame(IDXGISwapChain* sc)
    {
        __try { FrameWork(sc); }
        __except (EXCEPTION_EXECUTE_HANDLER) { static int n = 0; if (n++ < 5) Log("exception 0x%08lx while %s (frame skipped)", GetExceptionCode(), g_stage && *g_stage ? g_stage : "weaving"); }
    }

    static HRESULT STDMETHODCALLTYPE HookPresent(IDXGISwapChain* sc, UINT sync, UINT flags)
    {
        auto orig = reinterpret_cast<PresentFn>(Original(sc, 8));
        if (t_inPresent++ == 0 && !(flags & DXGI_PRESENT_TEST)) SafeFrame(sc);
        HRESULT hr = orig(sc, sync, flags);
        t_inPresent--;
        return hr;
    }
    static HRESULT STDMETHODCALLTYPE HookPresent1(IDXGISwapChain1* sc, UINT sync, UINT flags, const DXGI_PRESENT_PARAMETERS* p)
    {
        auto orig = reinterpret_cast<Present1Fn>(Original(sc, 22));
        if (t_inPresent++ == 0 && !(flags & DXGI_PRESENT_TEST)) SafeFrame(sc);
        HRESULT hr = orig(sc, sync, flags, p);
        t_inPresent--;
        return hr;
    }
    static HRESULT STDMETHODCALLTYPE HookResizeBuffers(IDXGISwapChain* sc, UINT n, UINT w, UINT h, DXGI_FORMAT f, UINT fl)
    {
        Release11(sc); Release12(sc);   // the buffers must not be referenced while they are resized
        return reinterpret_cast<ResizeBuffersFn>(Original(sc, 13))(sc, n, w, h, f, fl);
    }
    static HRESULT STDMETHODCALLTYPE HookResizeBuffers1(IDXGISwapChain3* sc, UINT n, UINT w, UINT h, DXGI_FORMAT f, UINT fl, const UINT* mask, IUnknown* const* queues)
    {
        Release11(sc); Release12(sc);
        return reinterpret_cast<ResizeBuffers1Fn>(Original(sc, 39))(sc, n, w, h, f, fl, mask, queues);
    }

    // Geo-11 (3DMigoto 1.3.16) hands the game its own swap chain wrapper, and that wrapper answers IDXGISwapChain2/3 with
    // E_NOINTERFACE. Games that need them (Planet Zoo: its colour-space check) then never draw a frame (a white window). Every
    // real swap chain on Windows 10/11 has IDXGISwapChain3, so a wrapper that refuses it gets this adapter: the old methods go
    // to the wrapper (Present, GetBuffer, ResizeBuffers: Geo-11 still renders both eyes), the new ones are answered as Direct3D
    // 11 defines them (back buffer 0 is always the current one; sRGB is the colour space).
    class SwapChain3Adapter final : public IDXGISwapChain3
    {
        std::atomic<ULONG> m_refs{ 1 };
        IDXGISwapChain1* m_w;   // the wrapper (one reference held)
    public:
        explicit SwapChain3Adapter(IDXGISwapChain1* w) : m_w(w) { m_w->AddRef(); }
        ~SwapChain3Adapter() { m_w->Release(); }
        // IUnknown
        HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** out) override
        {
            if (!out) return E_POINTER;
            if (riid == __uuidof(IDXGISwapChain2) || riid == __uuidof(IDXGISwapChain3)) { *out = static_cast<IDXGISwapChain3*>(this); AddRef(); return S_OK; }
            return m_w->QueryInterface(riid, out);   // IDXGISwapChain/1, IUnknown, …: the wrapper itself
        }
        ULONG STDMETHODCALLTYPE AddRef() override { return ++m_refs; }
        ULONG STDMETHODCALLTYPE Release() override { ULONG n = --m_refs; if (n == 0) delete this; return n; }
        // IDXGIObject / IDXGIDeviceSubObject
        HRESULT STDMETHODCALLTYPE SetPrivateData(REFGUID g, UINT n, const void* d) override { return m_w->SetPrivateData(g, n, d); }
        HRESULT STDMETHODCALLTYPE SetPrivateDataInterface(REFGUID g, const IUnknown* u) override { return m_w->SetPrivateDataInterface(g, u); }
        HRESULT STDMETHODCALLTYPE GetPrivateData(REFGUID g, UINT* n, void* d) override { return m_w->GetPrivateData(g, n, d); }
        HRESULT STDMETHODCALLTYPE GetParent(REFIID r, void** p) override { return m_w->GetParent(r, p); }
        HRESULT STDMETHODCALLTYPE GetDevice(REFIID r, void** p) override { return m_w->GetDevice(r, p); }
        // IDXGISwapChain
        HRESULT STDMETHODCALLTYPE Present(UINT s, UINT f) override { return m_w->Present(s, f); }
        HRESULT STDMETHODCALLTYPE GetBuffer(UINT b, REFIID r, void** s) override { return m_w->GetBuffer(b, r, s); }
        HRESULT STDMETHODCALLTYPE SetFullscreenState(BOOL f, IDXGIOutput* t) override { return m_w->SetFullscreenState(f, t); }
        HRESULT STDMETHODCALLTYPE GetFullscreenState(BOOL* f, IDXGIOutput** t) override { return m_w->GetFullscreenState(f, t); }
        HRESULT STDMETHODCALLTYPE GetDesc(DXGI_SWAP_CHAIN_DESC* d) override { return m_w->GetDesc(d); }
        HRESULT STDMETHODCALLTYPE ResizeBuffers(UINT n, UINT w, UINT h, DXGI_FORMAT f, UINT fl) override { return m_w->ResizeBuffers(n, w, h, f, fl); }
        HRESULT STDMETHODCALLTYPE ResizeTarget(const DXGI_MODE_DESC* m) override { return m_w->ResizeTarget(m); }
        HRESULT STDMETHODCALLTYPE GetContainingOutput(IDXGIOutput** o) override { return m_w->GetContainingOutput(o); }
        HRESULT STDMETHODCALLTYPE GetFrameStatistics(DXGI_FRAME_STATISTICS* s) override { return m_w->GetFrameStatistics(s); }
        HRESULT STDMETHODCALLTYPE GetLastPresentCount(UINT* c) override { return m_w->GetLastPresentCount(c); }
        // IDXGISwapChain1
        HRESULT STDMETHODCALLTYPE GetDesc1(DXGI_SWAP_CHAIN_DESC1* d) override { return m_w->GetDesc1(d); }
        HRESULT STDMETHODCALLTYPE GetFullscreenDesc(DXGI_SWAP_CHAIN_FULLSCREEN_DESC* d) override { return m_w->GetFullscreenDesc(d); }
        HRESULT STDMETHODCALLTYPE GetHwnd(HWND* h) override { return m_w->GetHwnd(h); }
        HRESULT STDMETHODCALLTYPE GetCoreWindow(REFIID r, void** u) override { return m_w->GetCoreWindow(r, u); }
        HRESULT STDMETHODCALLTYPE Present1(UINT s, UINT f, const DXGI_PRESENT_PARAMETERS* p) override { return m_w->Present1(s, f, p); }
        BOOL STDMETHODCALLTYPE IsTemporaryMonoSupported() override { return m_w->IsTemporaryMonoSupported(); }
        HRESULT STDMETHODCALLTYPE GetRestrictToOutput(IDXGIOutput** o) override { return m_w->GetRestrictToOutput(o); }
        HRESULT STDMETHODCALLTYPE SetBackgroundColor(const DXGI_RGBA* c) override { return m_w->SetBackgroundColor(c); }
        HRESULT STDMETHODCALLTYPE GetBackgroundColor(DXGI_RGBA* c) override { return m_w->GetBackgroundColor(c); }
        HRESULT STDMETHODCALLTYPE SetRotation(DXGI_MODE_ROTATION r) override { return m_w->SetRotation(r); }
        HRESULT STDMETHODCALLTYPE GetRotation(DXGI_MODE_ROTATION* r) override { return m_w->GetRotation(r); }
        // IDXGISwapChain2 (only meaningful for waitable / composition swap chains, which a wrapped game window is not)
        HRESULT STDMETHODCALLTYPE SetSourceSize(UINT, UINT) override { return DXGI_ERROR_INVALID_CALL; }
        HRESULT STDMETHODCALLTYPE GetSourceSize(UINT* w, UINT* h) override
        {
            DXGI_SWAP_CHAIN_DESC1 d{}; HRESULT hr = m_w->GetDesc1(&d);
            if (w) *w = d.Width; if (h) *h = d.Height;
            return hr;
        }
        HRESULT STDMETHODCALLTYPE SetMaximumFrameLatency(UINT n) override
        {
            IDXGIDevice1* dev = nullptr; HRESULT hr = m_w->GetDevice(__uuidof(IDXGIDevice1), (void**)&dev);
            if (SUCCEEDED(hr)) { hr = dev->SetMaximumFrameLatency(n); dev->Release(); }
            return hr;
        }
        HRESULT STDMETHODCALLTYPE GetMaximumFrameLatency(UINT* n) override
        {
            IDXGIDevice1* dev = nullptr; HRESULT hr = m_w->GetDevice(__uuidof(IDXGIDevice1), (void**)&dev);
            if (SUCCEEDED(hr)) { hr = dev->GetMaximumFrameLatency(n); dev->Release(); }
            return hr;
        }
        HANDLE STDMETHODCALLTYPE GetFrameLatencyWaitableObject() override { return nullptr; }
        HRESULT STDMETHODCALLTYPE SetMatrixTransform(const DXGI_MATRIX_3X2_F*) override { return DXGI_ERROR_INVALID_CALL; }
        HRESULT STDMETHODCALLTYPE GetMatrixTransform(DXGI_MATRIX_3X2_F*) override { return DXGI_ERROR_INVALID_CALL; }
        // IDXGISwapChain3
        UINT STDMETHODCALLTYPE GetCurrentBackBufferIndex() override { return 0; }   // Direct3D 11: buffer 0 is always the back buffer
        HRESULT STDMETHODCALLTYPE CheckColorSpaceSupport(DXGI_COLOR_SPACE_TYPE c, UINT* support) override
        {
            if (!support) return E_INVALIDARG;
            *support = c == DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709 ? DXGI_SWAP_CHAIN_COLOR_SPACE_SUPPORT_FLAG_PRESENT : 0;
            return S_OK;
        }
        HRESULT STDMETHODCALLTYPE SetColorSpace1(DXGI_COLOR_SPACE_TYPE c) override { return c == DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709 ? S_OK : E_INVALIDARG; }
        HRESULT STDMETHODCALLTYPE ResizeBuffers1(UINT n, UINT w, UINT h, DXGI_FORMAT f, UINT fl, const UINT*, IUnknown* const*) override { return m_w->ResizeBuffers(n, w, h, f, fl); }
    };

    using QueryInterfaceFn = HRESULT(STDMETHODCALLTYPE*)(IUnknown*, REFIID, void**);
    static HRESULT STDMETHODCALLTYPE HookWrapperQI(IUnknown* self, REFIID riid, void** out)
    {
        HRESULT hr = reinterpret_cast<QueryInterfaceFn>(Original(self, 0))(self, riid, out);
        if (hr == E_NOINTERFACE && out && (riid == __uuidof(IDXGISwapChain2) || riid == __uuidof(IDXGISwapChain3)))
        {
            IDXGISwapChain1* w = nullptr;
            if (SUCCEEDED(reinterpret_cast<QueryInterfaceFn>(Original(self, 0))(self, __uuidof(IDXGISwapChain1), (void**)&w)) && w)
            {
                *out = static_cast<IDXGISwapChain3*>(new SwapChain3Adapter(w));
                w->Release();
                static int n = 0; if (n++ < 3) Log("IDXGISwapChain%d asked of a wrapped swap chain (Geo-11): answered by OdySee's adapter", riid == __uuidof(IDXGISwapChain3) ? 3 : 2);
                return S_OK;
            }
        }
        return hr;
    }

    HMODULE SystemDxgi();

    // A readable pointer-sized value at p (no fault on freed or guard memory).
    static bool ReadPtr(const void* p, void** out)
    {
        MEMORY_BASIC_INFORMATION mi{};
        if (!p || !VirtualQuery(p, &mi, sizeof(mi)) || mi.State != MEM_COMMIT || (mi.Protect & (PAGE_NOACCESS | PAGE_GUARD))) return false;
        if (!(mi.Protect & (PAGE_READONLY | PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY))) return false;
        if ((const BYTE*)p + sizeof(void*) > (const BYTE*)mi.BaseAddress + mi.RegionSize) return false;
        *out = *static_cast<void* const*>(p);
        return true;
    }

    // The real DXGI swap chain inside a wrapper (Geo-11's): the first of the wrapper's fields that points to an object whose
    // method table lies in Windows' own dxgi.dll.
    static IUnknown* RealInside(IUnknown* wrapper)
    {
        HMODULE sys = SystemDxgi(); if (!sys) return nullptr;
        auto base = (const BYTE*)sys;
        auto nt = (const IMAGE_NT_HEADERS*)(base + ((const IMAGE_DOS_HEADER*)base)->e_lfanew);
        const BYTE* end = base + nt->OptionalHeader.SizeOfImage;
        for (int i = 1; i < 32; i++)
        {
            void* field = nullptr; void* table = nullptr;
            if (!ReadPtr((void**)wrapper + i, &field) || !field || field == wrapper) continue;
            if (!ReadPtr(field, &table) || (const BYTE*)table < base || (const BYTE*)table >= end) continue;
            IDXGISwapChain3* sc3 = nullptr;
            if (SUCCEEDED(static_cast<IUnknown*>(field)->QueryInterface(__uuidof(IDXGISwapChain3), (void**)&sc3)) && sc3) { sc3->Release(); return static_cast<IUnknown*>(field); }
        }
        return nullptr;
    }

    static void HookSwapChain(IUnknown* obj, IUnknown* deviceOrQueue)
    {
        if (!obj) return;
        {
            // a swap chain without IDXGISwapChain3 is a wrapper (Geo-11): let it answer IDXGISwapChain2/3 through the adapter, and
            // weave on the real swap chain inside it, after Geo-11 has drawn both eyes into the picture (its own Present runs first)
            IDXGISwapChain3* probe3 = nullptr; IDXGISwapChain1* probe1 = nullptr;
            bool wrapper = FAILED(obj->QueryInterface(__uuidof(IDXGISwapChain3), (void**)&probe3)) && SUCCEEDED(obj->QueryInterface(__uuidof(IDXGISwapChain1), (void**)&probe1)) && probe1;
            if (probe3) probe3->Release();
            if (wrapper)
            {
                PatchSlot(probe1, 0, (void*)&HookWrapperQI);
                IUnknown* real = RealInside(probe1);
                Log("swap chain %p has no IDXGISwapChain3 (a wrapper, Geo-11): OdySee's adapter answers it; real swap chain inside: %p", (void*)probe1, (void*)real);
                probe1->Release();
                if (real) { HookSwapChain(real, deviceOrQueue); return; }
            }
            else if (probe1) probe1->Release();
        }
        IDXGISwapChain* sc = nullptr;
        if (SUCCEEDED(obj->QueryInterface(__uuidof(IDXGISwapChain), (void**)&sc)))
        {
            PatchSlot(sc, 8, (void*)&HookPresent);
            PatchSlot(sc, 13, (void*)&HookResizeBuffers);
            RememberQueue(sc, deviceOrQueue);
            sc->Release();
        }
        IDXGISwapChain1* sc1 = nullptr;
        if (SUCCEEDED(obj->QueryInterface(__uuidof(IDXGISwapChain1), (void**)&sc1))) { PatchSlot(sc1, 22, (void*)&HookPresent1); sc1->Release(); }
        IDXGISwapChain3* sc3 = nullptr;
        if (SUCCEEDED(obj->QueryInterface(__uuidof(IDXGISwapChain3), (void**)&sc3))) { PatchSlot(sc3, 39, (void*)&HookResizeBuffers1); sc3->Release(); }
    }

    // Loaded into the game beside Geo-11 in hook mode (GTA V): Geo-11 catches every swap chain of the process and ends the game
    // ("FATAL: Unsupported DirectX Version") when one is created on a Direct3D 12 queue (an overlay, after the loading screen).
    // We sit in front of it in the factory, so such a request is turned down here; the game itself uses Direct3D 11.
    // Geo-11 (hook mode) loads after us and writes its own handlers into the factory's method table, keeping our hook as its
    // "original": it then sees every swap chain first. The watchdog below puts our hook back in front and keeps Geo-11's
    // handler here, so we call it ourselves (D3D11 swap chains still reach Geo-11). When it calls its "original" (= our hook)
    // the re-entry guard sends that call to the real DXGI function.
    static void** s_factoryTable = nullptr;
    static void* s_front[32] = {};
    static thread_local int t_inFactory = 0;
    template <class Fn, class... A> static HRESULT CallFactory(void* self, int slot, A... a)
    {
        void* front = s_front[slot];
        if (front && t_inFactory == 0)
        {
            t_inFactory++;
            HRESULT hr = reinterpret_cast<Fn>(front)(a...);
            t_inFactory--;
            return hr;
        }
        return reinterpret_cast<Fn>(Original(self, slot))(a...);
    }

    // Loaded into the game beside Geo-11 (hook mode): Geo-11 also hands out its own factory objects, which never pass our hooks,
    // and ends the game on any Direct3D 12 swap chain. So no Direct3D 12 device can be created in this process at all (what a PC
    // without Direct3D 12 would answer): the overlay that wants one goes without. The game itself is Direct3D 11.
    static HRESULT WINAPI NoD3D12CreateDevice(IUnknown*, D3D_FEATURE_LEVEL, REFIID, void** out)
    {
        if (out) *out = nullptr;
        HMODULE caller = nullptr; wchar_t name[MAX_PATH] = L"?";
        if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCWSTR)_ReturnAddress(), &caller)) GetModuleFileNameW(caller, name, MAX_PATH);
        static int n = 0; if (n++ < 5) Log("Direct3D 12 device refused for %ls (Geo-11 in hook mode would end the game on its swap chain)", name);
        return DXGI_ERROR_UNSUPPORTED;
    }
    static void BlockD3D12()
    {
        wchar_t sys[MAX_PATH]; GetSystemDirectoryW(sys, MAX_PATH);
        HMODULE d3d12 = LoadLibraryW((std::wstring(sys) + L"\\d3d12.dll").c_str());   // loaded now, so the patch is in place before anyone calls it
        BYTE* fn = d3d12 ? (BYTE*)GetProcAddress(d3d12, "D3D12CreateDevice") : nullptr;
        if (!fn) { Log("d3d12.dll not found: nothing to block"); return; }
        BYTE jump[12] = { 0x48, 0xB8, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xE0 };   // mov rax, NoD3D12CreateDevice; jmp rax
        void* target = (void*)&NoD3D12CreateDevice; memcpy(jump + 2, &target, sizeof(target));
        DWORD old;
        if (!VirtualProtect(fn, sizeof(jump), PAGE_EXECUTE_READWRITE, &old)) { Log("D3D12CreateDevice could not be blocked (%lu)", GetLastError()); return; }
        memcpy(fn, jump, sizeof(jump));
        VirtualProtect(fn, sizeof(jump), old, &old);
        FlushInstructionCache(GetCurrentProcess(), fn, sizeof(jump));
        Log("Direct3D 12 blocked in this process (the game is Direct3D 11; Geo-11 in hook mode would end it on a Direct3D 12 swap chain)");
    }

    static bool RefuseD3D12(IUnknown* dev)
    {
        if (!g_injected || !g_set.blockD3D12 || !dev) return false;   // GTA V: Social Club must hook its Direct3D 12 test swap chain
        ID3D12CommandQueue* q = nullptr;
        if (FAILED(dev->QueryInterface(__uuidof(ID3D12CommandQueue), (void**)&q)) || !q) return false;
        q->Release();
        static int n = 0; if (n++ < 3) Log("Direct3D 12 swap chain turned down (an overlay): Geo-11 in hook mode would end the game");
        return true;
    }

    static HRESULT STDMETHODCALLTYPE HookCreateSwapChain(IDXGIFactory* f, IUnknown* dev, DXGI_SWAP_CHAIN_DESC* d, IDXGISwapChain** out)
    {
        if (RefuseD3D12(dev)) { if (out) *out = nullptr; return DXGI_ERROR_UNSUPPORTED; }
        HRESULT hr = CallFactory<CreateSwapChainFn>(f, 10, f, dev, d, out);
        if (SUCCEEDED(hr) && out && *out) { Log("swap chain created (CreateSwapChain)"); HookSwapChain(*out, dev); }
        return hr;
    }
    static HRESULT STDMETHODCALLTYPE HookForHwnd(IDXGIFactory2* f, IUnknown* dev, HWND w, const DXGI_SWAP_CHAIN_DESC1* d, const DXGI_SWAP_CHAIN_FULLSCREEN_DESC* fs, IDXGIOutput* o, IDXGISwapChain1** out)
    {
        if (RefuseD3D12(dev)) { if (out) *out = nullptr; return DXGI_ERROR_UNSUPPORTED; }
        HRESULT hr = CallFactory<ForHwndFn>(f, 15, f, dev, w, d, fs, o, out);
        if (SUCCEEDED(hr) && out && *out) { Log("swap chain created (CreateSwapChainForHwnd)"); HookSwapChain(*out, dev); }
        return hr;
    }
    static HRESULT STDMETHODCALLTYPE HookForCoreWindow(IDXGIFactory2* f, IUnknown* dev, IUnknown* w, const DXGI_SWAP_CHAIN_DESC1* d, IDXGIOutput* o, IDXGISwapChain1** out)
    {
        HRESULT hr = CallFactory<ForCoreWindowFn>(f, 16, f, dev, w, d, o, out);
        if (SUCCEEDED(hr) && out && *out) HookSwapChain(*out, dev);
        return hr;
    }
    static HRESULT STDMETHODCALLTYPE HookForComposition(IDXGIFactory2* f, IUnknown* dev, const DXGI_SWAP_CHAIN_DESC1* d, IDXGIOutput* o, IDXGISwapChain1** out)
    {
        if (RefuseD3D12(dev)) { if (out) *out = nullptr; return DXGI_ERROR_UNSUPPORTED; }
        HRESULT hr = CallFactory<ForCompositionFn>(f, 24, f, dev, d, o, out);
        if (SUCCEEDED(hr) && out && *out) HookSwapChain(*out, dev);
        return hr;
    }

    static void HookFactory(IUnknown* obj)
    {
        IDXGIFactory* f = nullptr;
        if (obj && SUCCEEDED(obj->QueryInterface(__uuidof(IDXGIFactory), (void**)&f))) { PatchSlot(f, 10, (void*)&HookCreateSwapChain); if (!s_factoryTable) s_factoryTable = *reinterpret_cast<void***>(f); f->Release(); }
        IDXGIFactory2* f2 = nullptr;
        if (obj && SUCCEEDED(obj->QueryInterface(__uuidof(IDXGIFactory2), (void**)&f2)))
        {
            PatchSlot(f2, 15, (void*)&HookForHwnd);
            PatchSlot(f2, 16, (void*)&HookForCoreWindow);
            PatchSlot(f2, 24, (void*)&HookForComposition);
            f2->Release();
        }
    }

    // Loaded into the game: for three minutes, put our factory hooks back in front whenever something replaced them.
    static DWORD WINAPI FactoryWatch(LPVOID)
    {
        struct { int slot; void* hook; } slots[] = { { 10, (void*)&HookCreateSwapChain }, { 15, (void*)&HookForHwnd }, { 16, (void*)&HookForCoreWindow }, { 24, (void*)&HookForComposition } };
        int retaken[32] = {};
        for (int i = 0; i < 720 && s_factoryTable; i++)
        {
            for (auto& e : slots)
            {
                void* cur = s_factoryTable[e.slot];
                if (cur == e.hook || retaken[e.slot] >= 3) continue;
                DWORD old;
                if (!VirtualProtect(&s_factoryTable[e.slot], sizeof(void*), PAGE_EXECUTE_READWRITE, &old)) continue;
                s_front[e.slot] = cur;
                s_factoryTable[e.slot] = e.hook;
                VirtualProtect(&s_factoryTable[e.slot], sizeof(void*), old, &old);
                retaken[e.slot]++;
                Log("DXGI factory slot %d had been taken over (Geo-11 in hook mode): OdySee in front again, it calls %p", e.slot, cur);
            }
            Sleep(250);
        }
        return 0;
    }

    // ------------------------------------------------------------------ start-up
    using CreateFactoryFn = HRESULT(WINAPI*)(REFIID, void**);
    using CreateFactory2Fn = HRESULT(WINAPI*)(UINT, REFIID, void**);
    static CreateFactoryFn s_sysCreate = nullptr, s_sysCreate1 = nullptr, s_nextCreate = nullptr, s_nextCreate1 = nullptr;
    static CreateFactory2Fn s_sysCreate2 = nullptr, s_nextCreate2 = nullptr;
    static INIT_ONCE s_init = INIT_ONCE_STATIC_INIT;

    HMODULE SystemDxgi()
    {
        if (!s_sysDxgi)
        {
            wchar_t sys[MAX_PATH]; GetSystemDirectoryW(sys, MAX_PATH);
            s_sysDxgi = LoadLibraryW((std::wstring(sys) + L"\\dxgi.dll").c_str());
        }
        return s_sysDxgi;
    }

    static BOOL CALLBACK InitOnce(PINIT_ONCE, PVOID, PVOID*)
    {
        wchar_t path[MAX_PATH]; GetModuleFileNameW(g_module, path, MAX_PATH);
        g_dir = path; g_dir = g_dir.substr(0, g_dir.find_last_of(L"\\/") + 1);
        GetModuleFileNameW(nullptr, path, MAX_PATH);
        g_exeName = path; g_exeName = g_exeName.substr(g_exeName.find_last_of(L"\\/") + 1);
        LoadSettings();
        // rewritten each run; shared so the Hub (and you) can read it while the game runs
        // one log per program: several processes of a game can load the same dll (GW2 and its browser helpers)
        if (g_set.log) s_log = _wfsopen((g_dir + L"OdySeeLayer-" + g_exeName.substr(0, g_exeName.find_last_of(L'.')) + L".log").c_str(), L"w", _SH_DENYNO);
        Log("OdySee in-game layer 1.0 in %ls (%ls, pid %lu)", g_dir.c_str(), g_exeName.c_str(), GetCurrentProcessId());
        Log("settings: 3D %d, swap %d, lens %d, latency %d, separation %.1f, convergence %.3f", g_set.enable3D, g_set.swapEyes, g_set.lens, g_set.latencyFrames, g_set.separation, g_set.convergence);
        CreateShared();

        HMODULE sys = SystemDxgi();
        if (!sys) { Log("system dxgi.dll could not be loaded (%lu)", GetLastError()); return TRUE; }
        s_sysCreate = (CreateFactoryFn)GetProcAddress(sys, "CreateDXGIFactory");
        s_sysCreate1 = (CreateFactoryFn)GetProcAddress(sys, "CreateDXGIFactory1");
        s_sysCreate2 = (CreateFactory2Fn)GetProcAddress(sys, "CreateDXGIFactory2");

        // patch the real factory class before anything else can wrap it
        IUnknown* probe = nullptr;
        if (s_sysCreate1 && SUCCEEDED(s_sysCreate1(__uuidof(IDXGIFactory1), (void**)&probe))) { HookFactory(probe); /* kept: the patched table stays valid */ }
        else Log("could not create a DXGI factory to hook");
        // the other creation functions can hand out factories of another class (own method table): those too. GTA V's overlay
        // created its Direct3D 12 swap chain on a CreateDXGIFactory factory that the table above did not cover.
        IUnknown* probe0 = nullptr; IUnknown* probe2 = nullptr;
        if (s_sysCreate && SUCCEEDED(s_sysCreate(__uuidof(IDXGIFactory), (void**)&probe0))) HookFactory(probe0);
        if (s_sysCreate2 && SUCCEEDED(s_sysCreate2(0, __uuidof(IDXGIFactory2), (void**)&probe2))) HookFactory(probe2);
        if (g_injected && g_set.blockD3D12) BlockD3D12();
        if (g_injected) { HANDLE t = CreateThread(nullptr, 0, FactoryWatch, nullptr, 0, nullptr); if (t) CloseHandle(t); }
        {
            AcquireSRWLockShared(&s_patchLock);
            std::vector<void**> tables; for (auto& p : s_patches) if (std::find(tables.begin(), tables.end(), p.table) == tables.end()) tables.push_back(p.table);
            Log("DXGI factory hooked: %zu slots on %zu method tables (factories %p / %p / %p)", s_patches.size(), tables.size(), (void*)probe0, (void*)probe, (void*)probe2);
            ReleaseSRWLockShared(&s_patchLock);
        }

        if (!g_set.chain.empty())
        {
            s_next = LoadLibraryW((g_dir + g_set.chain).c_str());
            if (s_next)
            {
                s_chained = true;
                s_nextCreate = (CreateFactoryFn)GetProcAddress(s_next, "CreateDXGIFactory");
                s_nextCreate1 = (CreateFactoryFn)GetProcAddress(s_next, "CreateDXGIFactory1");
                s_nextCreate2 = (CreateFactory2Fn)GetProcAddress(s_next, "CreateDXGIFactory2");
                Log("next layer loaded: %ls", g_set.chain.c_str());
            }
            else Log("next layer %ls not loaded (%lu)", g_set.chain.c_str(), GetLastError());
        }
        ReShadeAttach();
        // the SR service is contacted only once a big game window presents (IsMain): helper processes that load this dll
        // too (Guild Wars 2: CefHost.exe, its embedded browser) never become SR clients
        return TRUE;
    }

    void Init() { InitOnceExecuteOnce(&s_init, InitOnce, nullptr, nullptr); }

    HRESULT CreateFactory(int kind, UINT flags, REFIID riid, void** out)
    {
        Init();
        HRESULT hr = E_FAIL;
        if (kind == 2) hr = s_nextCreate2 ? s_nextCreate2(flags, riid, out) : s_sysCreate2 ? s_sysCreate2(flags, riid, out) : E_NOINTERFACE;
        else if (kind == 1) hr = s_nextCreate1 ? s_nextCreate1(riid, out) : s_sysCreate1 ? s_sysCreate1(riid, out) : E_NOINTERFACE;
        else hr = s_nextCreate ? s_nextCreate(riid, out) : s_sysCreate ? s_sysCreate(riid, out) : E_NOINTERFACE;
        // a next layer returns its own wrapper: never patch that (we would run before its effects); the real class is patched
        if (SUCCEEDED(hr) && !s_chained && out && *out) HookFactory(static_cast<IUnknown*>(*out));
        return hr;
    }
}

// ---------------------------------------------------------------------- exports
// The rarely used dxgi exports are forwarded unchanged by Forward.asm (any signature); it calls ResolveForwards once.
extern "C"
{
    void* g_fwd[32] = {};
    static const char* const s_fwdNames[] = {
        "ApplyCompatResolutionQuirking", "CompatString", "CompatValue", "DXGID3D10CreateDevice", "DXGID3D10CreateLayeredDevice",
        "DXGID3D10GetLayeredDeviceSize", "DXGID3D10RegisterLayers", "DXGIDeclareAdapterRemovalSupport", "DXGIDisableVBlankVirtualization",
        "DXGIDumpJournal", "DXGIGetDebugInterface1", "DXGIReportAdapterConfiguration", "PIXBeginCapture", "PIXEndCapture",
        "PIXGetCaptureState", "SetAppCompatStringPointer", "UpdateHMDEmulationStatus",
    };
    void ResolveForwards()
    {
        HMODULE sys = layer::SystemDxgi();
        if (!sys) return;
        for (size_t i = 0; i < sizeof(s_fwdNames) / sizeof(s_fwdNames[0]); i++)
            if (!g_fwd[i]) g_fwd[i] = (void*)GetProcAddress(sys, s_fwdNames[i]);
    }

    HRESULT WINAPI OdyCreateDXGIFactory(REFIID riid, void** f) { return layer::CreateFactory(0, 0, riid, f); }
    HRESULT WINAPI OdyCreateDXGIFactory1(REFIID riid, void** f) { return layer::CreateFactory(1, 0, riid, f); }
    HRESULT WINAPI OdyCreateDXGIFactory2(UINT flags, REFIID riid, void** f) { return layer::CreateFactory(2, flags, riid, f); }

    // lets ReShade show this dll by name in its add-on list
    __declspec(dllexport) const char* NAME = "OdySee";
    __declspec(dllexport) const char* DESCRIPTION = "OdySee in-game layer: SR weaving and the OdySee 3D settings.";
}

// Loaded into a running game by OdySee (OdySeeLayer.dll, not as the game's dxgi.dll): for games that load dxgi.dll only from
// System32 (GTA V). No export is called then, so the start-up runs on its own thread (never inside DllMain: loader lock). It
// patches the real DXGI factory class, so the swap chain the game creates afterwards is hooked as usual.
// GTA V: the Rockstar Games Launcher adds -scEnableOverlayV3 (the new overlay of November 2026, drawn with Direct3D 12). Beside
// geo-11 its Direct3D 12 hook fails ("Failed to hook DirectX12 DLL") and the game waits on "Initialisierung" for it. Without
// the switch Social Club uses its older overlay, which hooks the game's Direct3D 11. Blanked in the process's command line
// (same length) before Social Club starts and reads it; only when OdySeeLayer.ini next to this dll says strip_overlay_v3=1.
static int StripArg(const wchar_t* arg)
{
    int n = 0;
    if (wchar_t* w = GetCommandLineW()) for (wchar_t* p = wcsstr(w, arg); p; p = wcsstr(p, arg)) { for (size_t i = 0; arg[i]; i++) p[i] = L' '; n++; }
    char a[64] = {}; WideCharToMultiByte(CP_ACP, 0, arg, -1, a, sizeof(a), nullptr, nullptr);
    if (char* c = GetCommandLineA()) for (char* p = strstr(c, a); p; p = strstr(p, a)) { for (size_t i = 0; a[i]; i++) p[i] = ' '; n++; }
    return n;
}

static DWORD WINAPI InjectedStart(LPVOID)
{
    wchar_t ini[MAX_PATH]; GetModuleFileNameW(layer::g_module, ini, MAX_PATH);
    if (wchar_t* slash = wcsrchr(ini, L'\\')) wcscpy_s(slash + 1, MAX_PATH - (slash + 1 - ini), L"OdySeeLayer.ini");
    int stripped = GetPrivateProfileIntW(L"Layer", L"strip_overlay_v3", 0, ini) ? StripArg(L"-scEnableOverlayV3") : -1;
    // weave=0 and block_d3d12=0: only here for the switch above (GTA V beside wiz3D or the SpatialLabs geo-11, which weave
    // themselves). No DXGI hooks then: wiz3D wraps DXGI too, and our factory hooks under its wrapper crashed GTA V while it
    // created its swap chain.
    if (!GetPrivateProfileIntW(L"Layer", L"weave", 1, ini) && !GetPrivateProfileIntW(L"Layer", L"block_d3d12", 1, ini))
    {
        wchar_t logf[MAX_PATH]; wcscpy_s(logf, ini);
        if (wchar_t* slash = wcsrchr(logf, L'\\')) wcscpy_s(slash + 1, MAX_PATH - (slash + 1 - logf), L"OdySeeLayer-switch.log");
        if (FILE* f = _wfopen(logf, L"a")) { fprintf(f, "loaded into the game only for the overlay switch: -scEnableOverlayV3 removed (%d place(s)), no DXGI hooks\n", stripped); fclose(f); }
        return 0;
    }
    layer::g_injected = true;
    layer::Init();
    layer::Log("loaded into the game as %ls (not as its dxgi.dll): DXGI hooked from inside", L"OdySeeLayer.dll");
    if (stripped >= 0) layer::Log("-scEnableOverlayV3 removed from the command line (%d place(s)): Social Club uses its older Direct3D 11 overlay", stripped);
    return 0;
}

BOOL WINAPI DllMain(HINSTANCE h, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        layer::g_module = h; DisableThreadLibraryCalls(h);
        wchar_t path[MAX_PATH]; GetModuleFileNameW(h, path, MAX_PATH);
        const wchar_t* name = wcsrchr(path, L'\\'); name = name ? name + 1 : path;
        if (_wcsicmp(name, L"dxgi.dll") != 0) { HANDLE t = CreateThread(nullptr, 0, InjectedStart, nullptr, 0, nullptr); if (t) CloseHandle(t); }
    }
    return TRUE;
}
