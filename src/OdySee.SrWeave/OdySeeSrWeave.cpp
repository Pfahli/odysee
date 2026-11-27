// OdySee SR weave shim: a thin C interface over the LeiaSR DX11 weaver, so OdySee (C#) can show glasses-free 3D on SR
// displays such as the Samsung Odyssey 3D, in a normal window (runtime >= 1.34) or full screen.
//
// It needs NO Leia SDK to build and contains no Leia code: the few interfaces it uses are declared below (only the
// virtual method order matters for the binary layout), and the functions are looked up at run time in the LeiaSR
// runtime that the Samsung Odyssey 3D Hub installs (C:\Program Files\LeiaSR\Platform\bin):
//   SimulatedRealityCore.dll     SR::SRContext::create(NetworkMode), SRContext::initialize(), SRContext::deleteSRContext
//   SimulatedRealityDirectX.dll  SR::CreateDX11Weaver(SRContext*, ID3D11DeviceContext*, HWND, IDX11Weaver1**)
// The caller must make the runtime folder searchable (AddDllDirectory) before calling osw_create.
//
// Per frame (as in the SDK's directx11_weaving example): render the side-by-side views into a texture, osw_set_input
// once (or when it changes), bind the window's back buffer as render target, osw_weave, then Present.

#include <windows.h>
#include <d3d11.h>
#include <cstdint>
#include <typeindex>
#include <chrono>
#include <thread>

#define OSW_API extern "C" __declspec(dllexport)

namespace osw
{
    // Binary-compatible declarations of the runtime's interfaces (same bases, same virtual method order).
    struct IDestroyable { virtual void destroy() = 0; };
    struct IQueryInterface { protected: virtual void* queryInterface(std::type_index type) = 0; };
    struct IWeaverBase1 : virtual IQueryInterface
    {
        virtual void setWindowHandle(HWND handle) = 0;
        virtual void weave() = 0;
        virtual void enableLateLatching(bool enable) = 0;
        virtual bool isLateLatchingEnabled() const = 0;
        virtual void setShaderSRGBConversion(bool read, bool write) = 0;
        virtual void setLatencyInFrames(uint64_t latencyInFrames) = 0;
        virtual void setLatency(uint64_t latency) = 0;
        virtual uint64_t getLatency() const = 0;
        virtual void getPredictedEyePositions(float left[3], float right[3]) = 0;
    protected:
        virtual ~IWeaverBase1() = default;
    };
    struct IDX11Weaver1 : virtual IDestroyable, virtual IQueryInterface, virtual IWeaverBase1
    {
        virtual void setInputViewTexture(ID3D11ShaderResourceView* texture, int width, int height, DXGI_FORMAT format) = 0;
        virtual void setContext(ID3D11DeviceContext* context) = 0;
    protected:
        virtual ~IDX11Weaver1() = 0;
    };
    inline IDX11Weaver1::~IDX11Weaver1() {}

    using CreateContextFn = void* (*)(int networkMode);                    // static SRContext* SRContext::create(NetworkMode)
    using ContextMemberFn = void (*)(void* self);                          // void SRContext::initialize() (x64: this = 1st arg)
    using DeleteContextFn = void (*)(void* context);                       // static void SRContext::deleteSRContext(SRContext*)
    using CreateDX11WeaverFn = int (*)(void* context, ID3D11DeviceContext*, HWND, IDX11Weaver1**);

    constexpr int NonBlockingClientMode = 5;

    struct Api
    {
        CreateContextFn createContext = nullptr;
        ContextMemberFn initialize = nullptr;
        DeleteContextFn deleteContext = nullptr;
        CreateDX11WeaverFn createDX11Weaver = nullptr;
        bool loaded = false;
    };
    Api g_api;

    bool Load()
    {
        if (g_api.loaded) return true;
        HMODULE core = LoadLibraryExW(L"SimulatedRealityCore.dll", nullptr, LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
        HMODULE dx = LoadLibraryExW(L"SimulatedRealityDirectX.dll", nullptr, LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
        if (!core || !dx) return false;
        g_api.createContext = reinterpret_cast<CreateContextFn>(GetProcAddress(core, "?create@SRContext@SR@@SAPEAV12@W4NetworkMode@12@@Z"));
        g_api.initialize = reinterpret_cast<ContextMemberFn>(GetProcAddress(core, "?initialize@SRContext@SR@@QEAAXXZ"));
        g_api.deleteContext = reinterpret_cast<DeleteContextFn>(GetProcAddress(core, "?deleteSRContext@SRContext@SR@@SAXPEAV12@@Z"));
        g_api.createDX11Weaver = reinterpret_cast<CreateDX11WeaverFn>(GetProcAddress(dx,
            "?CreateDX11Weaver@SR@@YA?AW4WeaverErrorCode@@PEAVSRContext@1@PEAUID3D11DeviceContext@@PEAUHWND__@@PEAPEAVIDX11Weaver1@1@@Z"));
        g_api.loaded = g_api.createContext && g_api.initialize && g_api.deleteContext && g_api.createDX11Weaver;
        return g_api.loaded;
    }
}

struct OswWeaver
{
    void* context = nullptr;
    osw::IDX11Weaver1* weaver = nullptr;
};

// Error codes: 0 ok, 1 SR service not reachable, 2 weaver creation failed, 3 exception, 4 bad arguments, 5 runtime not found
OSW_API int osw_create(ID3D11DeviceContext* d3dContext, HWND window, double timeoutSeconds, void** out)
{
    if (!d3dContext || !out) return 4;
    *out = nullptr;
    if (!osw::Load()) return 5;
    auto w = new OswWeaver();
    auto start = std::chrono::steady_clock::now();
    while (!w->context)
    {
        try { w->context = osw::g_api.createContext(osw::NonBlockingClientMode); } // throws when SRService is not reachable
        catch (...) {}
        if (w->context) break;
        if (std::chrono::duration<double>(std::chrono::steady_clock::now() - start).count() > timeoutSeconds) { delete w; return 1; }
        std::this_thread::sleep_for(std::chrono::milliseconds(200));
    }
    try
    {
        if (osw::g_api.createDX11Weaver(w->context, d3dContext, window, &w->weaver) != 0 || !w->weaver)
        {
            osw::g_api.deleteContext(w->context); delete w; return 2;
        }
        osw::g_api.initialize(w->context); // after creating the weaver, as in the SDK example
    }
    catch (...)
    {
        if (w->weaver) w->weaver->destroy();
        if (w->context) osw::g_api.deleteContext(w->context);
        delete w; return 3;
    }
    *out = w;
    return 0;
}

// texture: side-by-side views (left | right), each view viewWidth × height pixels
OSW_API void osw_set_input(void* h, ID3D11ShaderResourceView* texture, int viewWidth, int height, int dxgiFormat)
{
    auto w = static_cast<OswWeaver*>(h);
    if (w && w->weaver) w->weaver->setInputViewTexture(texture, viewWidth, height, static_cast<DXGI_FORMAT>(dxgiFormat));
}

OSW_API void osw_set_context(void* h, ID3D11DeviceContext* d3dContext)
{
    auto w = static_cast<OswWeaver*>(h);
    if (w && w->weaver) w->weaver->setContext(d3dContext);
}

// weaves into the currently bound render target (the window's back buffer); the caller presents
OSW_API void osw_weave(void* h)
{
    auto w = static_cast<OswWeaver*>(h);
    if (w && w->weaver) { try { w->weaver->weave(); } catch (...) {} }
}

OSW_API void osw_set_srgb(void* h, int read, int write)
{
    auto w = static_cast<OswWeaver*>(h);
    if (w && w->weaver) w->weaver->setShaderSRGBConversion(read != 0, write != 0);
}

OSW_API void osw_set_latency_frames(void* h, unsigned long long frames)
{
    auto w = static_cast<OswWeaver*>(h);
    if (w && w->weaver) w->weaver->setLatencyInFrames(frames);
}

// predicted eye positions in mm (display coordinates), as the weaver uses them
OSW_API void osw_eyes(void* h, float* left3, float* right3)
{
    auto w = static_cast<OswWeaver*>(h);
    if (w && w->weaver && left3 && right3) w->weaver->getPredictedEyePositions(left3, right3);
}

OSW_API void osw_destroy(void* h)
{
    auto w = static_cast<OswWeaver*>(h);
    if (!w) return;
    try { if (w->weaver) w->weaver->destroy(); } catch (...) {}   // weaver before context (it uses the context)
    try { if (w->context) osw::g_api.deleteContext(w->context); } catch (...) {}
    delete w;
}
