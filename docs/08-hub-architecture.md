# OdySee Hub: architecture of the open 3D game hub

Goal: one open hub that makes games 3D on **any LeiaSR display**. The Samsung Odyssey 3D comes first; Acer SpatialLabs, Lenovo and others follow. It does what TrueGame and the Odyssey 3D Hub do, but with open components, an open profile database and no device-vendor gate.

```
┌───────────────────────────── OdySee Hub (WPF) ─────────────────────────────┐
│ Library UI · per-game settings · display panel · log                        │
└──────────────┬───────────────────────────────┬──────────────────────────────┘
               │                               │
      OdySee.Games                       OdySee.Core
 ┌─────────────┴──────────────┐   ┌───────────┴─────────────────────────────┐
 │ GameLibrary (scanners)     │   │ Displays: IStereoDisplay                 │
 │   Steam · Epic · GOG · manual   │   OdysseyDisplay  (MTK bus + SR)         │
 │ ProfileDatabase (open JSON)│   │   GenericSrDisplay (SR lens hint only)   │
 │ Pipelines: IStereoPipeline │   │ SrRuntimeLocator (Samsung/Acer/Leia)     │
 │   Geo11Pipeline            │──▶│ Proxy / Bus / Ddc / Sr / Hub pipe        │
 │   ReShadePipeline          │   └──────────────────────────────────────────┘
 │   SamsungHubPipeline (OH/1/1, UEVR, Samsung's own titles)
 │   (SbsPlayerPipeline: pending player RE)
 │ InstallJournal (backup/restore of every file touched)
 └─────────────────────────────┘
```

## 1. Display layer (device-agnostic)
* `IStereoDisplay { Name, Vendor, IsPresent, Set3D(bool), State, Capabilities }`
* **OdysseyDisplay**: 3D via the MTK bus (`ProxyClient`, docs/re/01). Status: PIP, pivot, 3D-capable source.
* **GenericSrDisplay**: any LeiaSR display. 3D via the SR lens hint (`SrPlatform`). Acer, Lenovo and others use this until they get their own backend.
* **Detection**: the EDID manufacturer ID from WMI `WmiMonitorID` (`SAM` / `ACR` / …) plus the presence of an SR runtime.
* **SrRuntimeLocator** probes, in order: `HKLM\SOFTWARE\Dimenco\Simulated Reality` (default value), then `C:\Program Files\LeiaSR\Platform\bin` (Samsung / Leia), then `C:\Program Files\Acer\SpatialLabs\Platform\bin` (Acer). This removes TrueGame's hard-coded Acer path (blocker G7 in docs/re/05).

## 2. Game library
Store scanners are written from scratch (TrueGame and the Samsung Hub do the same thing; we copy no code):
* **Steam**: `HKLM\SOFTWARE\(WOW6432Node\)Valve\Steam\InstallPath` → `steamapps\libraryfolders.vdf` → `appmanifest_<id>.acf` (`installdir`, `name`) → `common\<installdir>`
* **Epic**: `%ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item` (JSON: `DisplayName`, `InstallLocation`, `LaunchExecutable`, `AppName`)
* **GOG**: `HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\<id>` (`gameName`, `path`, `exe`)
* **Manual**: any exe

## 3. Open profile database (`profiles/*.json`, in this repo)
One file per game. It has a match block and one or more stereo modes in priority order:
```json
{
  "id": "hell-is-us",
  "title": "Hell Is Us",
  "match": { "steamAppId": 1620730, "exe": ["HellIsUs-Win64-Shipping.exe"] },
  "modes": [
    { "type": "samsung-hub", "tier": "Ultimate" },
    { "type": "geo11", "fix": { "source": "user", "notes": "community fix" }, "iniOverrides": { "[Stereo]": { "separation": "45" } } },
    { "type": "reshade-depth", "shader": "Rendepth.fx", "preset": { "Depth_Strength": "1.0" } }
  ],
  "graphics": { "fpsCap": null, "vsync": false, "fullscreen": "borderless" },
  "notes": "Tested on Odyssey 3D, 165 Hz"
}
```
* Mode types: `geo11` (true geometry stereo, woven in-game through SR), `reshade-depth` (depth→SBS + weave), `native-sbs` (game renders SBS/TAB), `samsung-hub` (launch through Samsung's service, for titles in Samsung's GameInfo), `sbs-player` (pending).
* **No 60 fps / VSync forcing by default.** That is a TrueGame profile choice, not a hardware limit (docs/re/05 §refresh).
* Community input: the Samsung GameInfo titles (Samsung's free list, used as metadata only), the 3d-game-optimizer catalog and HelixMod/Geo-11 fix lists. Every entry carries its own provenance.

## 4. Pipelines
`IStereoPipeline { Type, CheckRequirements(env) → issues, Prepare(game, mode) → InstallJournal, Launch(), Restore() }`

| Pipeline | What it does | Requirements | Weaving |
|---|---|---|---|
| **Geo11Pipeline** | Copies the Geo-11 `d3d11.dll` / `d3dx.ini` / `ShaderFixes` (+ the per-game fix) into the game folder, copies the SR DLLs from the located runtime, applies `d3dx.ini` overrides | Geo-11 package supplied by the user (official Geo-11 release), SR runtime | in-game, Geo-11 SR output |
| **ReShadePipeline** | Installs ReShade (`dxgi.dll`/`d3d11.dll`) + depth shader + preset, ReShade.ini paths | ReShade files supplied by the user (official reshade.me installer), Rendepth/SuperDepth3D | SR weaver add-on (3DGameBridge, GPL, installed by the user) or SBS player |
| **SamsungHubPipeline** | Sends `OH/1/1/...` to Samsung's service | Odyssey 3D Hub installed, title in Samsung GameInfo | UEVR, Samsung's stack |
| **SbsPlayerPipeline** | Game in SBS → Samsung `Odyssey3DPlayer` weaves a capture of the window | pending docs/re/07 | capture + re-present |

**InstallJournal**: every file a pipeline adds or overwrites is recorded, and originals are backed up under `%LOCALAPPDATA%\OdySee\journal\<gameId>\`. `Restore()` runs on game exit. On hub start it runs again for any journal left open, which handles crash recovery. Game folders stay clean, like TrueGame's undo but crash-safe.

**Redistribution rule**: the hub ships **no** Geo-11, ReShade, SR, Samsung or Acer binaries. The user points the hub at their own downloads or installs (Settings → Tools). Fixes keep their authors' terms.

## 5. Display ⇄ game coupling
Before launch the hub calls `display.Set3D(true)` (Odyssey: bus `Set3dFlag`, with an optional watchdog keep-alive that drops back to 2D if the hub dies). On exit it restores 2D. Refresh: whatever the game and the panel allow, with the Windows refresh rate left at 165 Hz. A per-game `fpsCap` is optional.

## 6. Findings that shape the next steps (docs/re/06, 07)
* **SR runtimes are vendor-neutral.** Samsung 1.36.4 and Acer 1.34.10 ship byte-identical product lists (62 displays, matched by EDID; Odyssey = product `ET`) and identical calibration configs. One hub really can drive every LeiaSR display.
* **`Odyssey3DSDK.dll`** (in Samsung's GameLauncher module) is a stand-alone SBS→weave SDK: `create_odyssey3d_factory_instance` → `create_view_mapping` → `create_sbs_mapper_dx11/dx12(ctx, dev, ctx, w, h, hwnd)`, wrapping `SR::PredictingDX11Weaver`. It is the cleanest hook for depth-3D (ReShade SBS → weave) on the Odyssey. Still open: the vtable order (needs a runtime trace or the C++ toolchain).
* **Samsung's player** takes any SBS window (`<hwnd> true <cudaCores>`), so the SbsPlayerPipeline is implementable now. It adds capture latency.
* **Samsung's launch = UEVR injection + IFEO `Debugger` redirect** (`IfeoLauncher.Console.exe --session`), and "Ultimate" titles get native in-game 3D through `-Odyssey3DForceEnabled=true`.

## 7. Roadmap
1. ✅ Display + bus layer (OdySee.Core)
2. ▶ Game library, profile DB, journal, Geo-11 / ReShade / Samsung-Hub pipelines, Library UI (this branch)
3. SBS player pipeline + refresh tuning (after docs/re/06 and docs/re/07)
4. Own SR weaver ReShade add-on (C++, needs a toolchain + the Leia SDK headers) as a clean, non-GPL alternative to 3DGameBridge
5. More display backends (Acer, Lenovo), Linux userspace backend (docs/07)
