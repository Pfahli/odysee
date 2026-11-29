// OdySee in-game layer: common declarations (see Layer.cpp for the overview).
#pragma once
#define WIN32_LEAN_AND_MEAN
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <dxgi1_6.h>
#include <d3d11_1.h>
#include <d3d12.h>
#include <string>
#include <atomic>
#include "LayerShared.h"
#include "SrApi.h"

namespace layer
{
    struct Settings
    {
        int enable3D = 1, swapEyes = 0, lens = 1, latencyFrames = 1, reshadeEffects = 1, log = 1;
        int weave = 1;
        int blockD3D12 = 1;              // loaded into a game: refuse Direct3D 12 devices (Geo-11 in hook mode ends the game on them)                   // 0: no weaving, no SR connection (another weaver does it: GTA V's SpatialLabs geo-11)
        float separation = -1.f, convergence = -1.f;
        std::wstring chain;              // next dxgi layer to load from the same folder (ReShade64.dll), empty = system dxgi
        std::string reshadeEffectFiles;  // ';'-separated effect files whose settings the Hub shows (SuperDepth3D.fx;Rendepth.fx)
    };

    extern HMODULE g_module;
    extern Settings g_set;
    extern OslShared* g_shared;
    extern std::wstring g_dir;           // folder of this dll
    extern std::wstring g_exeName;
    extern bool g_injected;              // loaded into the game by OdySee (Geo-11 in hook mode beside it), not as its dxgi.dll
    extern const char* volatile g_stage; // what a frame is doing right now (named in the log after a fault)

    void Log(const char* fmt, ...);
    void SaveDefaults();

    // ---- SR runtime (SrRuntime.cpp)
    enum class SrState { Idle = 0, Connecting = 1, Ready = 2, Missing = 3, Failed = 4 };
    SrState SrStateNow();
    void SrStart();                      // loads the runtime and connects to the SR service on a worker thread
    void* SrContext();                   // non-null once connected
    bool SrFinishInit();                 // creates the lens hint and calls SRContext::initialize once (render thread, after a weaver exists)
    void SrSetLens(bool on);
    bool SrLensOn();
    sr::CreateDX11WeaverFn SrCreateDX11();
    sr::CreateDX12WeaverFn SrCreateDX12();

    // ---- per-frame state shared by both APIs
    struct FrameMode { bool weave3D; bool swap; };
    FrameMode CurrentMode();
    DXGI_FORMAT TypelessOf(DXGI_FORMAT f);
    DXGI_FORMAT ViewFormatOf(DXGI_FORMAT f);   // plain (non-sRGB) view: the weaver copies values unchanged

    // ---- Direct3D 11 / 12 weaving (Weave11.cpp / Weave12.cpp); both return false when the swap chain is not theirs
    bool Weave11(IDXGISwapChain* sc);
    void Release11(IDXGISwapChain* sc);       // before ResizeBuffers
    bool Weave12(IDXGISwapChain* sc);
    void Release12(IDXGISwapChain* sc);
    void RememberQueue(IDXGISwapChain* sc, IUnknown* deviceOrQueue);
    void ForgetSwapChain(IDXGISwapChain* sc);

    // ---- bridges (Bridges.cpp)
    void Geo11Frame(IUnknown* device);        // once per woven frame: connects to Geo-11's nvapi, applies depth/convergence
    void ReShadeAttach();                     // after ReShade is loaded: registers this dll as a ReShade add-on
    void ReShadeFrame();                      // applies queued uniform / effect changes, refreshes the uniform list
    void ReShadeSave();

    // ---- status
    void StatusFrame(int api, bool weaving, UINT w, UINT h, DXGI_FORMAT fmt);
}
