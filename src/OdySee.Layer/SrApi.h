// Binary-compatible declarations of the few LeiaSR runtime interfaces the layer uses (same bases and virtual method
// order as the runtime's classes; only the layout matters). No Leia SDK is needed to build: the functions are looked
// up at run time in the runtime the Samsung Odyssey 3D Hub installs (C:\Program Files\LeiaSR\Platform\bin).
#pragma once
#include <windows.h>
#include <d3d11.h>
#include <d3d12.h>
#include <cstdint>
#include <typeindex>

namespace sr
{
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
        // texture holds both views side by side; width = one view
        virtual void setInputViewTexture(ID3D11ShaderResourceView* texture, int width, int height, DXGI_FORMAT format) = 0;
        virtual void setContext(ID3D11DeviceContext* context) = 0;
    protected:
        virtual ~IDX11Weaver1() = 0;
    };
    inline IDX11Weaver1::~IDX11Weaver1() {}
    struct IDX12Weaver1 : virtual IDestroyable, virtual IQueryInterface, virtual IWeaverBase1
    {
        virtual void setInputViewTexture(ID3D12Resource* texture, int width, int height, DXGI_FORMAT format) = 0;
        virtual void setOutputFormat(DXGI_FORMAT format) = 0;
        virtual void setCommandList(ID3D12GraphicsCommandList* commandList) = 0;
        virtual void setViewport(D3D12_VIEWPORT viewport) = 0;
        virtual void setScissorRect(D3D12_RECT scissorRect) = 0;
    protected:
        virtual ~IDX12Weaver1() = 0;
    };
    inline IDX12Weaver1::~IDX12Weaver1() {}

    // SR::SwitchableLensHint : SR::Sense. Slots: ~dtor, getName, getDescription, start, stop, enable, disable,
    // isEnabled, isEnabledByPreference. The string-returning slots are never called (placeholders keep the order).
    struct LensHint
    {
        virtual ~LensHint() {}
        virtual void slotGetName() = 0;
        virtual void slotGetDescription() = 0;
        virtual void start() = 0;
        virtual void stop() = 0;
        virtual void enable() = 0;
        virtual void disable() = 0;
        virtual bool isEnabled() = 0;
        virtual bool isEnabledByPreference() = 0;
    };

    using CreateContextFn = void* (*)(int networkMode);                     // static SRContext* SRContext::create(NetworkMode)
    using ContextMemberFn = void (*)(void* self);                           // void SRContext::initialize()
    using DeleteContextFn = void (*)(void* context);                        // static void SRContext::deleteSRContext(SRContext*)
    using CreateDX11WeaverFn = int (*)(void* context, ID3D11DeviceContext*, HWND, IDX11Weaver1**);
    using CreateDX12WeaverFn = int (*)(void* context, ID3D12Device*, HWND, IDX12Weaver1**);
    using CreateLensHintFn = LensHint* (*)(void* contextRef);               // static SwitchableLensHint* create(SRContext&)

    constexpr int NonBlockingClientMode = 5;
}
