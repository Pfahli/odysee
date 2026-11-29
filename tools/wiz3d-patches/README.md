# wiz3D patches

Source patches for [wiz3D](https://github.com/Stereopticon-Org/wiz3D) (LGPL-2.1), until they are upstream.

## overlay-modules-578b571.patch

Base: wiz3D commit `578b571` (nightly 2026-11-29). Fixes GTA V crashing beside wiz3D.

Rockstar's Social Club overlay creates its own Direct3D 11 device and swap chain through wiz3D's
`d3d11.dll` / `dxgi.dll`. wiz3D wrapped them as stereo objects and mapped the overlay's swap chain onto
the game's device. GTA V then crashed seconds after start (access violation in `socialclub.dll` ->
`d3d11`). With the patch, a profile setting lists such overlays (`<OverlayModule Value="socialclub.dll"/>`, GTA V's profile in
`BaseProfile.xml`), and everything they create stays real DirectX. `S3DAPI` reads the list (appended at the end of
`ProfileData`, so the offsets other DLLs use stay put); the wrapper exports `wiz3D_IsOverlayCall()`, which checks the call
stack against it and which the proxies call:

- `wiz3D-proxy/d3d11`: `D3D11CreateDevice(AndSwapChain)` with `socialclub.dll` on the call stack is not wrapped.
- `wiz3D-proxy/dxgi`: `CreateDXGIFactory*` from Social Club goes to the real `dxgi.dll` (like the diagnostic-shim list).
- `S3DWrapper10/DXGIFactoryWrapper.cpp`: its `CreateSwapChain(ForHwnd)` is not mapped to the game's device.
- `S3DWrapper10/Device11Proxy.cpp`: it keeps the real immediate context.

Tested 2026-11-29: GTA V Legacy 1.0.3889 (Steam, `-nobattleye`) reaches the menu and Story Mode in woven 3D.

## Build (x64, VS 2022 Build Tools)

The Build Tools need Microsoft's ATL (`Microsoft.VC.14.44.17.14.ATL.Headers.base` / `.X64.base`, unpacked anywhere):

```
msbuild S3DDriver.sln /t:S3DWrapperD3D10 /p:Configuration="Final Release" /p:Platform=x64 /p:PlatformToolset=v143 /p:VC_ATLMFC_IncludePath=<atl>\include /p:VC_LibraryPath_ATL_x64=<atl>\lib\x64
msbuild wiz3D-proxy\wiz3D-proxy.sln /p:Configuration=Release /p:Platform=x64 /p:PlatformToolset=v143
```

Copy `S3DAPI.dll`, `S3DWrapperD3D10.dll`, `d3d11.dll`, `dxgi.dll` and the `BaseProfile.xml` GTA V entry into `%LOCALAPPDATA%\OdySee\tools\wiz3d\build\wiz3D\Stereo-Injector\DX10-11\64-bit`.
`tools\wiz3d\patched.txt` pauses OdySee's wiz3D auto-update.
