# 01 — Ecosystem and reference projects (Odyssey 3D / LeiaSR)

Research date: 2026-11-24. Sources were read through web pages, the GitHub REST API and raw file views. Nothing was cloned or executed.

Legend: **[V]** verified from source code or official docs. **[R]** reported by a third party (forum, press, community repo). **[U]** unverified or inferred; confirm on hardware.

---

## 0. TL;DR

- The best technical reference is **Stereo Loom** (ex-SR Loom, MIT, C++), now at `Stereopticon-Org/StereoLoom`. It uses the full modern LeiaSR C++ SDK 1.36.2 (SRContext, `CreateDX11Weaver`/`CreateDX12Weaver`, SystemSense, SwitchableLensHint, IDisplayManager, Window2, HeadPoseTracker). It also contains `SamsungHub.cpp`, which documents the **Odyssey 3D Hub named pipe protocol** and the per-game config files. Its `docs/sdk-feature-inventory.md` is a header-by-header map of the SDK.
- The second-best reference is **DisplayXR `displayxr-leia-plugin`** (Apache-2.0). It weaves with DX11, DX12, OpenGL and Vulkan, delay-loads the SR DLLs from the registry, and documents a platform-state machine. Its docs are the best public write-up of weaver internals.
- **Leia now has a public repo, `LeiaInc/LeiaSR-Runtime`.** It promises redistributable runtime installers and an Apache-2.0 **v2 C SDK** (`sr_*.h`, loader, `find_package(LeiaSR)`). As of today it holds only a README, a LICENSE and a `draft/runtime-licence` branch. There are no releases or headers yet. **[V]** Watch this repo: it is the clean, licensable path for a C-ABI/P-Invoke library.
- **NewAxis** (MIT, C#/Avalonia) is a launcher and mod installer. It weaves through a third-party `Leia3DBridge.dll` (a C ABI), not the SR SDK directly. Where that DLL comes from is **[U]**.
- **3d-game-optimizer** (MIT, C#/WinUI 3) is an orchestration and catalog app. It is useful for its game catalog data and for the "route to the right tool" UX. It has no SR integration of its own.
- **STOmics/stereo3d is unrelated.** It is a spatial-transcriptomics 3D tissue reconstruction tool in Python. Drop it.
- **Rendepth** (MIT) is a ReShade depth-to-SBS shader. It pairs with **3DGameBridge / SimulatedRealityInjector** (GPL-3.0), a ReShade add-on that weaves SBS through the SR SDK inside the game process.
- The **Sony Spatial Reality Display is not a LeiaSR device.** It uses Sony's own SDK and eye sensing. **Lenovo ThinkVision 27 3D** being on LeiaSR is **[U]**: Lenovo marketing never names Leia.

---

## 1. Reference projects

### 1.1 NewAxis — https://github.com/marcussacana/NewAxis

| | |
|---|---|
| What | A free launcher and mod manager for "LeiaSR-compatible monitors": game detection, one-click mod install ("3D Ultra" = shader mods, "3D+" = ReShade), depth/popout/hotkey settings, AMD fixes, a GLB/OBJ model viewer and an mpv-based SBS video player. The roadmap lists Samsung and Lenovo games and Geo-11 community fixes. |
| Stack | C# / .NET, Avalonia (`.axaml`), OpenGL shaders, libmpv P/Invoke. |
| SR access | `Services/SRWeaverClient.cs` P/Invokes **`Leia3DBridge.dll`** (Cdecl) and never calls `SimulatedReality*.dll` directly. **[V]** The exports are listed below. |
| Mods | Mods are fetched from `marcussacana/NewAxisData` as `.7z` archives plus `index.json` / `community.json`. `MigotoExtractor.cs` and `ReshadeExtractor.cs` install 3Dmigoto and ReShade packages. |
| License | MIT. |

`Leia3DBridge.dll` C-ABI exports used by NewAxis **[V]**:

```
bool  InitializeLeia(int width, int height, HWND hwnd);
void  Weave(uint glTextureId, int width, int height);   // OpenGL SBS texture
void  DeinitializeLeia();
void  GetRecommendedResolution(out int w, out int h);
void  SetTrackingEnabled(bool);   void SetLatency(int frames);
void  SetSwapEyes(bool);          void SetLensHint(bool);
bool  IsSRAvailable();  bool IsContextValid();  bool IsLensEnabledState();
bool  RecoverContext();
bool  GetPredictedEyePositions(float left[3], float right[3]);
char* GetBridgeVersion();  bool GetLastLogMessage(char* buf, int max);
```

The bridge source and its license are **[U]**. The DLL is not in the repo tree. The mod names "3D Ultra" and "3D+" match Acer TrueGame terminology, so check the provenance and licensing of the redistributed mod packages before reusing any data. **[U]**

**Reuse:** the shape of the wrapper API, which is a good minimal C ABI for our game-dev library. Also the GamePathScanner and ModInstaller patterns and the MVVM Avalonia UI.

### 1.2 3d-game-optimizer — https://github.com/edwardlthompson/3d-game-optimizer

| | |
|---|---|
| What | A "one-click glasses-free 3D PC gaming hub". It discovers the Steam library and routes "Play in 3D" to **Acer TrueGame, Odyssey 3D Hub (≥1.3.5), UEVR, or ReShade** with pre-cached presets. It also has "Play in VR" via SteamVR/OpenXR and coexists with trainers (WeMod, Vortex, MO2). |
| Display detection | EDID signature plus model alias, with high/medium/low confidence levels (`docs/DISPLAY_VENDORS.md`). |
| SR access | None directly. It automates vendor software. |
| Data | A 686-title catalog, `docs/compatibility/LENTICULAR_GAMES.md` from `catalog-v2.json`, merged from TrueGame, UEVR profiles, VRto3D and 3D Vision lists. It tags titles as `odyssey-hub`, `truegame`, `uevr` or `reshade-depth`. |
| Stack | C# .NET 8, WinUI 3, an elevated helper, a Cloudflare Worker for Steam OpenID, and a GitHub Pages catalog. |
| License | MIT. The repo is mostly agent-generated scaffolding with 0 stars. Treat its data as unvetted. |

**Reuse:** the game catalog JSON (check each upstream source's terms), the launch-routing concept and the EDID detection approach.

### 1.3 SR-Loom → Stereo Loom — https://github.com/effcol/SR-Loom (now https://github.com/Stereopticon-Org/StereoLoom)

| | |
|---|---|
| What | A tray app that captures a screen, window or "looking glass" region, converts any stereo layout to SBS on the GPU, and outputs to an SR weaver, anaglyph, interleaved formats, HDMI frame-packing, Katanga shared texture or 3D Vision. It also exports head tracking to games via OpenTrack UDP, FreeTrack and TrackIR (NPClient), and keeps per-game and per-media profiles. |
| Stack | C++ / CMake / VS2022, x64, Dear ImGui. The LeiaSR SDK 1.36.2 sits in an untracked `lib/` directory. |
| SR access **[V]** | Delay-loads `SimulatedRealityCore.dll`, `SimulatedRealityDirectX.dll`, `SimulatedRealityDisplays.dll`, `SimulatedRealityFaceTrackers.dll`, `simulatedreality.dll` and `DimencoWeaving.dll`. Calls `SR::SRContext::create(lensPreference)` in a retry loop that catches `SR::ServerNotAvailableException`. Then: `SR::CreateDX11Weaver(ctx, immCtx, hwnd, &IDX11Weaver1*)` (or `CreateDX12Weaver`, or the deprecated `PredictingDX11Weaver`/`PredictingDX12Weaver` as fallback); `IWeaverSettings1` via `weaver->query<>()`; `SwitchableLensHint::create`; `SystemSense::create` with a SystemEventListener; `HeadPoseTracker::create`; `TryGetDisplayManagerInstance(ctx)->getPrimaryActiveSRDisplay()` for the display rect and recommended view size; `Window2` for `isWindowPartVisible`; ACT (anti-crosstalk) and late latching; `SRContext::deleteSRContext`. |
| Samsung Hub control **[V]** | See §4.3. It writes `\\.\pipe\Odyssey3DHubPipe` and edits `%APPDATA%\3DGameLauncher\<game>\config.txt` (`Odyssey3D_ShowSBS`). |
| Acer control | Writes `HKLM\SOFTWARE\Acer\SpatialLabs\Focus_Detection` and `HKLM\SOFTWARE\Microsoft\OEM\Device\Capture\NoPhysicalCameraLED` (camera popup). |
| Docs | `docs/sdk-feature-inventory.md` (a header-level SDK map, summarised in §2) and `docs/sr-non-primary-research.md` (the SR panel does **not** need to be the Windows primary display; the runtime finds it by EDID product codes `"AJ"`, `"D1"`, `"AN"`). |
| License | MIT for its own code. The SR SDK is proprietary and not redistributed. NV3D-Lib is LGPL-2.1. |

**Reuse:** the highest-value code to study and port: SR init and teardown, SystemSense handling, the lens-hint lifecycle, capture-to-weave, the Hub pipe protocol and the head-tracking bridges. MIT allows copying with attribution.

### 1.4 STOmics/stereo3d — https://github.com/STOmics/stereo3d

This project is **not relevant**. It is a Python tool for 3D spatiotemporal reconstruction from Stereo-seq spatial transcriptomics data. No license file is visible.

### 1.5 Rendepth ReShade — https://github.com/outmode/rendepth-reshade

| | |
|---|---|
| What | A ReShade effect (`Rendepth.fx`) that turns the depth buffer (via Generic Depth) into half-SBS or anaglyph, with eye-separation, depth-strength and parallax sliders, a performance mode and a stereo mouse cursor. It ships in the official ReShade installer. |
| SR access | None directly. For LeiaSR and Odyssey 3D it recommends the **3DGameBridge** ReShade add-on, which weaves the SBS output. |
| License | MIT. |

**Reuse:** a depth-to-SBS 2D-to-3D path for games without native stereo. We can bundle the shader.

### 1.6 Stereopticon — https://stereopticon.org/

An umbrella org (`Stereopticon-Org`, funded through Open Collective) with three parts:

- **Stereopticon app**: a universal stereo-3D game hub. It is in development and licensed LGPL-2.1.
- **wiz3D**: a per-eye render wrapper for DirectX/OpenGL games, based on iZ3D, supporting AMD HD3D and 3D Vision. LGPL-2.1, 162 stars.
- **Stereo Loom**: the weaver (§1.3). MIT.

It targets SpatialLabs and Odyssey 3D and weaves through the SR SDK directly, with no overlay window. **Reuse:** wiz3D for true geometry stereo (LGPL means dynamic linking only). This is the closest competitor and collaborator for our "custom hub" idea.

### 1.7 Other projects found (worth tracking)

| Project | What | License |
|---|---|---|
| [AlonBorodAHub/Odyssey-Stereo-Controls](https://github.com/AlonBorodAHub/Odyssey-Stereo-Controls) | A tray app with hotkeys for Hub SBS and 2D-to-3D video conversion, a popup disable, and auto-SBS by window title. It is the source of the Hub pipe protocol and of the `Odyssey3DPlayer.exe` command-line protocol (§4.3). | MIT (source in `source/`) |
| [LeiaInc/3DGameBridgeProjects](https://github.com/LeiaInc/3DGameBridgeProjects) / [BramTeurlings/3DGameBridge](https://github.com/BramTeurlings/3DGameBridge) / [3DGameBridgeGUI](https://github.com/BramTeurlings/3DGameBridgeGUI) | A ReShade add-on, "SimulatedRealityInjector", that weaves SBS in-game with DX9, DX10, DX11 and DX12 weavers. It is now independent of Leia. | **GPL-3.0** (copyleft; study it, don't link it) |
| [DisplayXR](https://github.com/DisplayXR) (`displayxr-runtime`, `displayxr-leia-plugin`, `displayxr-unity`, …) | An OpenXR runtime for 3D displays, with a Leia SR plug-in (DX11, DX12, GL and Vulkan weavers, EDID probe, eye-tracking listener, WGC capture, lens hints, multi-viewer). Leia's runtime README lists it as a pairing partner. | Plugin: Apache-2.0. Runtime: BSL-1.0 |
| [LeiaInc/LeiaSR-Runtime](https://github.com/LeiaInc/LeiaSR-Runtime) | Official runtime installers (silent install with `/S`) and the v2 C SDK. **Empty so far.** | SDK: Apache-2.0. Runtime: separate licence, "coming" |

---

## 2. LeiaSR SDK API surface

### 2.1 Availability and licensing

- The **C++ SDK** ("Simulated Reality SDK", Dimenco heritage) has historically come from the Leia developer portal or support site (`support.leiainc.com`, which now redirects to `support.immersity.ai`, a GitBook behind sign-in) and from `srappstore.com/develop`. The Native SDK guide says to request access at developer@leiainc.com. The public Doxygen mirror at `leiainc.github.io/SRSDK-Doxygen-Documentation` (v1.32.7, Feb 2025) **now returns 404**. **[V]**
- Stereo Loom builds against **SDK 1.36.2**. Its LICENSE refers to the SDK's "Notices, Terms & Conditions": the SDK is proprietary and not MIT-redistributable. **[V]** The exact redistribution terms of the C++ SDK are **[U]**. Assume you may not ship the headers or libs, and require users to install the SR Platform runtime.
- **New:** `LeiaInc/LeiaSR-Runtime` states that the runtime installers can be **redistributed unmodified and installed automatically by another product**, and that the v2 C SDK (headers, loader, CMake) is **Apache-2.0**. The runtime licence file and the first release are still pending. Latest is v1.39.0 (coming); the floor DisplayXR supports is 1.34.8. **[V for the stated intent; U for the final terms]**
- Unity and Unreal plugins exist: the "LeiaSR Unity Plugin Guide" and the Unreal "Manual Download and Import" page on the Leia support site. Download links are behind the portal. **[R]** DisplayXR provides open Unity and Unreal plugins over OpenXR as an alternative.

### 2.2 Runtime layout **[V]**

- The install dir is the default value of `HKLM\SOFTWARE\Dimenco\Simulated Reality` (for example `C:\Program Files\LeiaSR\Platform`). The DLLs live in `<dir>\bin`, alongside `SRService.exe` and dependencies such as `opencv_world343.dll`.
- The client DLLs are `SimulatedRealityCore.dll`, `SimulatedRealityDirectX.dll`, `SimulatedRealityOpenGL.dll`, `SimulatedRealityDisplays.dll`, `SimulatedRealityFaceTrackers.dll`, `simulatedreality.dll` and `DimencoWeaving.dll`. Vulkan has its own weaver DLL.
- Best practice from DisplayXR and Stereo Loom: **delay-load** these DLLs, resolve them from the registry rather than PATH, and handle a missing export gracefully (for example, an older runtime lacking `?CreateGLWeaver@SR@@…`).

### 2.3 C++ API (namespace `SR`), as observed in Stereo Loom and DisplayXR **[V]**

**Context**
- `SRContext::create(bool lensPreference)` throws `ServerNotAvailableException` if SRService is down.
- The constructor accepts a `NetworkMode` (`NonBlockingClientMode` is the default; `StandaloneMode` and others exist).
- `ctx->initialize()` is called after the senses and weaver are created.
- `SRContext::deleteSRContext(ctx)` destroys the context. Senses and the lens hint are owned by the context.

**Weavers (modern)**
- `CreateDX11Weaver(SRContext*, ID3D11DeviceContext*, HWND, IDX11Weaver1**)`
- `CreateDX12Weaver(SRContext*, ID3D12Device*, HWND, IDX12Weaver1**)`
- `CreateGLWeaver(SRContext&, HWND, IGLWeaver1**)`
- `CreateVulkanWeaver(SRContext&, VkDevice, VkPhysicalDevice, VkQueue, VkCommandPool, HWND, IVulkanWeaver1**)`

All of them return `WeaverErrorCode`. Every weaver inherits `IWeaverBase1` and `IWeaverSettings1`.

**`IWeaverBase1`**
- `setInputViewTexture(...)`: an SBS texture at full width. Vulkan takes separate left and right views and needs `setOutputFrameBuffer`.
- `weave()` / `weave(w,h[,x,y])`
- `enableLateLatching(bool)` / `isLateLatchingEnabled()`
- `setShaderSRGBConversion(read, write)`
- `setLatencyInFrames(n)` / `setLatency(µs)` / `getLatency()`
- `getPredictedEyePositions(float l[3], float r[3])`, in mm
- `setWindowHandle(HWND)`
- DX11 only: `setContext`
- DX12 only: `setOutputFormat`, `setViewport`, `setScissorRect`

**Deprecated weavers**
- `DX11WeaverBase`, `PredictingDX11Weaver`, `DX12Weaver`, `PredictingDX12Weaver`, `GLWeaver`, `PredictingGLWeaver`.
- They are still the only place to find `setACTMode(Off/Static/Dynamic)`, `setCrosstalkStatic/DynamicFactor`, `setContrast` and `canWeave`. Stereo Loom's `ApplyAct` uses them.

**Senses**
- `SystemSense::create(ctx)->openSystemEventStream(listener)`. The `SystemEvent` values are:

  | Group | Values |
  |---|---|
  | Context and service | `Info`, `ContextInvalid`, `SRUnavailable`, `SRRestored` |
  | Connection | `USBNotConnected[Resolved]`, `DisplayNotConnected[Resolved]` |
  | Display configuration | `Duplicated[Resolved]`, `NonNativeResolution[Resolved]` |
  | Device | `DeviceConnectedAndReady`, `DeviceDisconnected` |
  | Lens | `LensOn`, `LensOff` |
  | User | `UserFound`, `UserLost` |

- `EyeTracker::create(ctx)` (filtered) and `EyeTracker::createRaw(ctx)` give an `SR_eyePair` in mm.
- `PredictingEyeTracker::predict(latency_us, SR_eyePair&)` and `setFaceLostDelay`.
- `PredictingWeaverTracker` (cm, internal use) and `HeadPoseTracker` / `HeadPoseListener`.
- `HandTracker` (21 joints), `GestureAnalyser`, and `Camera` / `CameraController`. The camera API exposes raw tracker frames as `cv::Mat` and sets shutter and gain.
- `ApplicationSense::getApplicationNames()`.

**Lens**
- `SwitchableLensHint::create(ctx)` provides `enable()`, `disable()`, `isEnabled()` and `isEnabledByPreference()`. It is a preference aggregated across apps and takes effect asynchronously.
- The admin C API adds `disableByForce`, `enableDefaultSwitching`, lens firmware version and serial numbers.

**Display and window**
- `TryGetDisplayManagerInstance(ctx)` / `GetDisplayManagerInstance` (`extern "C"`) return a display manager. `getPrimaryActiveSRDisplay()` returns an `IDisplay`, which provides `identifier()`, `isValid()`, `getLocation()` and `getDefaultViewingPosition(x,y,z)`, along with recommended view size, physical size and so on.
- The legacy `Display::create(ctx)` and `Screen` APIs are deprecated.
- `Window2::create(ctx, hwnd)` provides `isWindowPartVisible` and `getScreenRect`.
- `WindowsDisplayUtilities.h` provides `getMonitorList`, `getKnownMonitors`, `isProductCodeSupported`, `hasNonNativeResolution` and `getMonitorRefreshRate`.
- Lens and calibration getters: `Dimenco::Weaver::GetSlant()`, `GetPx()`, `GetN()`, `GetDoN()`, `GetXTalkFactor()` and `GetBehaviorWhenNotTracking()`.

**Utility**
- `SR::Log::initialize(Verbosity, path, prefix)`. The runtime embeds a Breakpad crash handler.
- `getSRPlatformVersion()` (C API) returns `MAJOR.MINOR.PATCH.GITHASH`.

### 2.4 C API (P/Invoke surface)

The SDK ships a parallel C API in `*_c.h` headers. The Doxygen C# example (now 404; seen in search snippets) P/Invokes from `SimulatedRealityCore.dll` / `SimulatedRealityCore32.dll`: **[R]**

```
SRContext newSRContext();                 // create
void      initializeSRContext(SRContext);  // start all senses
void      deleteSRContext(SRContext);
// sense creators follow the same pattern, e.g. createSystemSense(ctx), createSystemEventListener(...),
// createHandTracker(ctx), createEyeTracker(ctx) …  (exact signatures: read the *_c.h headers)
// SimulatedRealityDisplays.dll: createSwitchableLensHint(ctx), lensEnableHint(h), lensDisableHint(h)  ← matches Odyssey 3D Hub imports
// version_c.h: const char* getSRPlatformVersion();
// displays_admin_c.h: disableByForce, enableDefaultSwitching, getVersion, getSerialNumber, getNewDeviceSerialNumbers
```

The **v2 C SDK** used by DisplayXR's Linux and macOS arms uses `sr*` names, for example `srLensEnable`, `srLensDisable`, `srWeaverSetWindowHandle` and `srWeaverSetMultiViewerMode`. Leia says this API will be public under Apache-2.0. **[V names / U full list]**

### 2.5 Typical init sequence (DX11)

1. Optionally call `SR::Log::initialize(...)`.
2. Resolve the SR dir from `HKLM\SOFTWARE\Dimenco\Simulated Reality` and delay-load the DLLs.
3. Call `SRContext::create(true)`. Retry while `ServerNotAvailableException` is thrown, because SRService may still be starting.
4. Create `SwitchableLensHint` (`enable()` when weaving starts), `SystemSense` plus a listener, and optionally `EyeTracker` or `HeadPoseTracker`.
5. Query `IDisplayManager` → `getPrimaryActiveSRDisplay()` for the panel rect, recommended per-eye size and default viewing position.
6. Call `CreateDX11Weaver(ctx, immediateContext, hwnd, &weaver)`, then `ctx->initialize()`.
7. Configure the weaver: `setShaderSRGBConversion`, `setLatencyInFrames(1–2)`, `enableLateLatching(true)`.
8. Each frame: render L and R into an SBS texture, call `setInputViewTexture` (on resize only), bind the backbuffer RTV and viewport, call `weave()`, then `Present`. Use `getPredictedEyePositions` to drive the off-axis cameras.
9. On `ContextInvalid` or `SRUnavailable`, tear down and rebuild. On `LensOff`, pause.
10. Shutdown: `lens->disable()`, destroy the weaver, then `SRContext::deleteSRContext(ctx)`.

For off-axis projection math, see DisplayXR [`displayxr-common`](https://github.com/DisplayXR/displayxr-common) (Apache-2.0).

---

## 3. Community tools and vendor equivalents

| Tool | Role | Notes |
|---|---|---|
| **3Dmigoto / Geo-11** | A shader-injection framework (DX11). Geo-11 is the variant that outputs SBS or TAB for non-3D-Vision displays. Fixes are published on [HelixMod](https://helixmod.blogspot.com) for games such as Days Gone, FF7 Remake and Witcher 3. | 3D Fix Manager added full Geo-11 support in v1.87, which allows SBS output to any display. [3D Fix Manager post](https://helixmod.blogspot.com.au/2017/05/3d-fix-manager.html). SBS output from Geo-11 can then be woven by Stereo Loom or 3DGameBridge. **[R]** |
| **3D Fix Manager** | Installs and launches Helix/Geo-11 fixes. | Possibly abandoned. **[R]** |
| **Helix Mod** | The DX9 equivalent for 3D Vision. | Legacy. |
| **SuperDepth3D** (BlueSkyDefender) | A ReShade depth-to-SBS shader. It is an alternative to Rendepth. | License not checked. **[U]** |
| **UEVR** | Injects stereo into UE4/UE5 games. Samsung's game launcher is UEVR-based: `%APPDATA%\3DGameLauncher\<game>\config.txt` contains UEVR keys plus `Odyssey3D_ShowSBS`. **[V via Stereo Loom]** | |
| **VRto3D / 3DVision4All** ([oneup03](https://oneup03.github.io/3DVision4All/docs/SbSTaB)) | SBS/TAB guides and tooling. | |
| **Acer SpatialLabs TrueGame** | Per-game 3D profiles built with Acer's proprietary shader/driver technique. Adds "3D Ultra" (a second virtual camera with developer data), "3D Sense" effect presets, and base profiles for Unity and Unreal. [Acer news](https://news.acer.com/acer-pushes-limits-of-3d-gaming-with-3d-ultra-mode-in-spatiallabs-truegame) | |
| **Acer SpatialLabs Go** | AI 2D-to-3D conversion of photos, video and YouTube. | |
| **Acer Experience Center / SR Platform** | The runtime and settings. | |
| **Lenovo 3D Explorer** | The ThinkVision 27 3D software hub ("60+ tools"), with Design Engine and an AI 2D-to-3D converter. | It being built on LeiaSR is **[U]**. Lenovo's pages do not name Leia. |
| **Sony SRD** | Sony's own SDK, eye sensing (USB 3.2 camera) and OpenXR plugin. | **Not LeiaSR** (corrects the brief). NewAxis lists Sony anyway, which is **[U]** / likely wrong. |

### Samsung game support and per-game profiles

- Samsung reports "60+" games (2026) with a target of **120+ by end of 2026**. Titles include Khazan, Stellar Blade, Lies of P: Overture, Hell Is Us and Cronos: The New Dawn. [Samsung GDC 2026](https://news.samsung.com/us/samsung-showcases-glasses-free-3d-hdr10-gaming-acclaimed-game-titles-gdc-2026/)
- Only titles listed inside the Hub can be launched in 3D. Hub links to Steam and asks for the installed path. [Samsung support](https://www.samsung.com/uk/support/displays/how-to-use-3d-on-the-odyssey-3d-gaming-monitor)
- A user reports that Hub 1.2.2 removed Enotria, Everspace 2 and FF7 Rebirth. **[R]**
- A MoguraVR article reports that a Samsung SDK supports DX11 and DX12. **[R/U]**
- **How profiles are applied:** Samsung's "3DGameLauncher" writes one UEVR-style `config.txt` per game under `%APPDATA%\3DGameLauncher\<game>\`. Keys include `Odyssey3D_ShowSBS` and `VR_DesktopRecordingFix_V2`. **[V via Stereo Loom source]**
- How the remaining (non-UE) games are handled is **[U]**. Reverse-engineering the Hub is the next step.

---

## 4. Odyssey 3D monitor control channels

### 4.1 Hardware and connection facts

- The monitor (model LS27FG90/902) is 4K, 165 Hz and lenticular, with a built-in **stereo camera** that must show as enabled in Device Manager. A red LED lights at the top when the camera is on. 3D **requires the supplied USB upstream cable** and 3D selected for that input port in the OSD. **[V Samsung]**
- **3D only works at 3840×2160.** It turns off if Adaptive-Sync/FreeSync is disabled, if the DP version changes between 1.1 and 1.4, or if Windows HDR is on. One viewer only. Viewing range is 55–95 cm and ±25°. **[V Samsung]**
- Samsung tells multi-monitor users to make the Odyssey the primary display. The SDK does **not** need this (Stereo Loom research). **[V]**
- **Camera interface:** whether the eye-tracking camera is a standard UVC device read by SRService is **[U]**. Evidence for it: Samsung's "stereo camera in Device Manager" wording and the SDK's `Camera` sense delivering frames as `cv::Mat`. Sony's SRD uses a USB 3.2 camera. **To verify locally:** read the USB VID/PID from Device Manager → Hardware Ids, and check for a camera-class device under the monitor's USB hub.
- The scaler vendor and USB VID (MediaTek `0x0E8D`?) are **[U]**. No public source was found.
- **DDC/CI / MCCS VCP codes:** no public documentation or community dumps were found. **[U]** Next step: use ControlMyMonitor or `GetCapabilitiesString` on the hardware to dump the capabilities string, then diff VCP values with 3D mode on and off.

### 4.2 Firmware

- Firmware is updated from a USB stick: the `.bin` goes at the root of a FAT32 stick and the update is run from the monitor. The G90XF needs the **M-F9037GCZA-xxxx** family. Flashing the M-F9027GCZA (non-3D G90) firmware removed 3D mode and made the PC see a generic display. [Thread](https://community.samsung.com/us/conversations/Monitors-and-Memory/Odyssey-G90XF-Wrong-Firmware-Removed-3D-Mode-Need-M-F9037GCZA/us_3282936) **[R]**
- This suggests the EDID and 3D capability are firmware-defined. SR detection is by EDID product code.

### 4.3 Samsung Hub IPC (from Stereo Loom / Odyssey Stereo Controls, MIT) **[V source; tested by authors on Hub 1.5.1]**

**Settings file**
- `%USERPROFILE%\AppData\LocalLow\Samsung\Odyssey3DHubUI\SettingsData\SettingsInfo.json`, which has a `"Settings"` object. The `LocalLow` path suggests a Unity UI. **[U]**

**Named pipe `\\.\pipe\Odyssey3DHubPipe`**
- The pipe may require admin.
- Message: one line, `OH/4/11/<13 values>\r\n`, with the values in this order:

  | # | Field | # | Field |
  |---|---|---|---|
  | 1 | `CurrOverlayKey` | 8 | `CursorType` |
  | 2 | `Curr3DModeKey` | 9 | `IsConvertVideoTo3D` |
  | 3 | `Curr3DDepthNegKey` | 10 | `IsAutoGameScan` |
  | 4 | `Curr3DDepthPosKey` | 11 | `IsAutoRun` |
  | 5 | `Curr3DPopoutNegKey` | 12 | `IsAutoConvert` |
  | 6 | `Curr3DPopoutPosKey` | 13 | `IsStandardVideo` |
  | 7 | `Language` | | |

- Values are formatted the way .NET `Convert.ToString` writes them (`True`/`False`).
- Hub persists the change to the JSON file within about 3 s.

**Video converter**
- `Odyssey3DPlayer.exe <targetHwnd> <sbs:true|false> <cudaCores>`. The CUDA core count is read from the Hub log after one conversion.
- A separate `Depth` process ("dEPTH") also exists.

**Per-game configs**
- `%APPDATA%\3DGameLauncher\<game>\config.txt`

### 4.4 Known user complaints (what to improve)

- Hub crashes, black-screens or refuses to start ("can only run when connected Samsung 3D monitor"). A Windows-update incompatibility was fixed in Hub 1.3.5. [Samsung TSG10010569](https://www.samsung.com/us/support/troubleshoot/TSG10010569/)
- The overlay UI won't close (Hub 1.2.2 bug). [TSG10010571](https://www.samsung.com/us/support/troubleshoot/TSG10010571/)
- The fullscreen "convert to 3D?" popup is intrusive. Two community tools exist only to disable it.
- 2D-to-3D video conversion is **NVIDIA-only** and limited to listed 30- and 40-series cards. RTX 50-series users report failures. **[R]**
- 3D stops working after hours and needs a reboot. Some users report 3D gone entirely after a Hub update. **[R]**
- Microsoft Store games are buggy to launch. There is a closed whitelist: only Hub-listed games can be played in 3D, and some titles were removed in updates. **[R]**
- **No HDR in 3D.** Users report ghosting and crosstalk. No console or capture-card SBS path, since the eye tracker only serves the PC. Samsung is unresponsive on the forums. [Megathread](https://community.samsung.com/us/conversations/Monitors-and-Memory/Samsung-Odyssey-3D-G90XF-Megathread/us_3464813) **[R]**
- Reddit threads were not reached by search. **[U]**

---

## 5. What we can reuse / license table

| Source | License | Reuse for game-dev library (a) | Reuse for custom Hub (b) | Caveat |
|---|---|---|---|---|
| Stereo Loom (`Stereopticon-Org/StereoLoom`) | MIT | SR init, weaver and SystemSense code patterns; SDK feature inventory | Capture→SBS→weave pipeline, Hub pipe control, per-app profiles, head-tracking export | Links the proprietary SR SDK, so build-time headers come from Leia |
| DisplayXR `displayxr-leia-plugin` | Apache-2.0 | DX11/12/GL/Vulkan weaver wrappers, delay-load hook, platform-state machine, lens-mode docs | Platform health and diagnostics UX | Pulls in the DisplayXR plugin ABI; NOTICE file required |
| DisplayXR `displayxr-common` / `-unity` / runtime | Apache-2.0 / BSL-1.0 | Off-axis projection, Unity plugin, OpenXR route ("support OpenXR and get Odyssey 3D") | | |
| LeiaSR v2 C SDK (`LeiaInc/LeiaSR-Runtime`) | Apache-2.0 (announced) | **Ideal base for a C-ABI / P/Invoke library** | Runtime auto-install (`/S`), redistribution allowed | Not released yet; runtime licence text pending |
| LeiaSR C++ SDK 1.3x | Proprietary | Needed today for headers and import libs | | Do not redistribute the SDK; users install the SR Platform |
| NewAxis | MIT | Minimal C-ABI design to mirror (`InitializeLeia`/`Weave`/…) | Launcher UI (Avalonia), game scanner, mod installer, mpv SBS player | `Leia3DBridge.dll` origin and license unknown; mod data provenance unknown |
| 3d-game-optimizer | MIT | | Catalog of 686 titles, launch routing, EDID detection, Steam sync | Agent-generated, unvetted; upstream catalog terms vary |
| Odyssey-Stereo-Controls | MIT | | Hub pipe, popup control, `Odyssey3DPlayer.exe` CLI | Undocumented Samsung interfaces; may break with Hub updates |
| Rendepth ReShade | MIT | | Bundle as a depth→SBS fallback | Depends on ReShade (BSD-3) |
| 3DGameBridge / SimulatedRealityInjector | GPL-3.0 | Reference only | Could be a separate GPL component that we launch but do not link | Copyleft |
| wiz3D / Stereopticon app | LGPL-2.1 | | True-geometry stereo wrapper for games | Dynamic linking only; publish modifications |
| 3Dmigoto / Geo-11 / HelixMod fixes | 3Dmigoto is MIT (**[U]** — check repo); fixes vary | | Install SBS fixes, weave via our weaver | Each fix has its own author and terms |
| STOmics/stereo3d | n/a | — | — | Unrelated |

---

## 6. Open items to verify on hardware

1. USB tree of the monitor: hub, camera VID/PID and class (UVC?), any HID or vendor interface (scaler / firmware updater).
2. The DDC/CI capabilities string and VCP codes; whether 3D mode or lens state can be read or toggled over DDC.
3. The exact C-ABI exports of `SimulatedRealityCore.dll` and `SimulatedRealityDisplays.dll` from the installed runtime: dump them locally with `dumpbin /exports` or REA. Cross-check against the Hub's P/Invokes.
4. The SR Platform version installed by the Hub (`getSRPlatformVersion`) and whether the v1.39 Leia runtime upgrades it cleanly.
5. Hub internals: how non-UE games are profiled, and the pipe protocol beyond `OH/4/11`.
6. Whether Lenovo ThinkVision 27 3D actually runs LeiaSR (EDID product code check).
