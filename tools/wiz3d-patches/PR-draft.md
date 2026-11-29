# Keep overlay devices unwrapped: `<OverlayModule>` profile setting (fixes GTA V crash with Social Club)

## Problem

GTA V Legacy (1.0.3889, Steam, Story Mode with `-nobattleye`) crashes a few seconds after start with wiz3D
(DX10-11 64-bit, SR weave). `wiz3D_proxy.log` shows the same access violation every time, on a thread of
Rockstar's Social Club:

```
Faulting module: C:\WINDOWS\system32\d3d11.dll + 0x19CE09
  [ 4] d3d11.dll+0x19CE09
  [ 5] d3d11.dll+0x1476DF
  [ 6] d3d11.dll+0x193A88
  [ 7] socialclub.dll+0x105500
  [ 8] socialclub.dll+0x1C06FB
```

Right before the crash the log shows Social Club creating its own device and swap chains for its overlay window
(`D3D11CreateDeviceAndSwapChain`, then `CreateSwapChain` with `Width=0 Height=0`, windowed). wiz3D wraps that device
as a `Device11Proxy` and `CreateSwapChain` maps the overlay's swap chain onto the game's device
(`g_pLastD3DDevice->MapDXGISwapChain`). Removing `-scEnableOverlayV3` or using `-scOfflineOnly` does not help.

## Fix

A per-game profile setting lists overlay DLLs whose own DirectX objects stay real:

```xml
<Profile Name="GTA V">
    <File Name="GTA5.exe" />
    <OverlayModule Value="socialclub.dll" />
```

- `S3DAPI`: `ProfileData::OverlayModules`, read from `<OverlayModule Value="..."/>` (repeatable). Appended after
  `FeatureEntries`, so the offsets the DX9 wrapper and output DLLs read across the DLL boundary do not move.
- `S3DWrapper10/proxy_factory.cpp`: new export `wiz3D_IsOverlayCall()`. True when a listed DLL is on the call stack
  (`RtlCaptureStackBackTrace`). Empty list = no change for every other game. It logs the list size once it changes.
- `S3DWrapper10/DXGIFactoryWrapper.cpp`: `CreateSwapChain` / `CreateSwapChainForHwnd` from an overlay pass straight to
  the real call and are not mapped onto the game's device.
- `S3DWrapper10/Device11Proxy.cpp`: the real-device `GetImmediateContext*` hooks hand an overlay the real context, not
  the stereo context proxy.
- `wiz3D-proxy/d3d11`: `D3D11CreateDevice(AndSwapChain)` from an overlay returns the real device (and swap chain).
- `wiz3D-proxy/dxgi`: `CreateDXGIFactory*` from an overlay goes to the real `dxgi.dll` (next to the diagnostic-shim list).
- `BaseProfile.xml`: `<OverlayModule Value="socialclub.dll" />` for GTA V.

## Testing

Windows 11, RTX 3080, Samsung Odyssey 3D (SR weave), GTA V Legacy 1.0.3889 on Steam:

- before: crash on the start-up loading screen in every run (7 of 7)
- after: start menu, Story Mode loads, woven 3D, 13 minutes in Story Mode without a crash (hard-coded first version);
  the profile-based version passes Social Club through and reaches the start menu without a crash

Not tested: other games with Social Club or other overlays. The stack check runs only on device/swap-chain/factory
creation and in the real-device `GetImmediateContext*` hooks, and only when the profile lists an overlay.

Built with VS 2022 (v143). The toolset in the projects is v145; nothing else changed in the build.
