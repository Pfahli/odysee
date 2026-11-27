# Odyssey 3D Hub 1.6.1: every feature and setting (visible **and hidden**)

One-page reference consolidated from the (private) reverse-engineering notes. Tags: **[UI]** = visible in the official UI · **[TRAY]** = tray menu only · **[HIDDEN]** = no UI · **[DEV]** = developer mode · **[SDK]** = exists in the SR SDK but the Hub never sets it.

## 1. Components and where they run

| Process | Role | Starts how |
|---|---|---|
| `Odyssey3DHubLauncher.exe` (WPF, **elevated**, ConfuserEx) | EULA, connection wizard, updater, starts Service + UI | Task Scheduler `\Samsung\Odyssey3DHub\Odyssey3DHub_AutoStart` → `--service` (at logon, elevated) |
| `Odyssey3DHubService.exe` (WPF tray) | pipe server, device monitor, SR lens bridge, video-conversion detector, game launcher, telemetry | Launcher (`--standard` for non-admins) |
| `Odyssey3DHubUI.exe` (Unity 3D UI, LeiaUnity 3.2.15) | game library, settings, guide | Launcher, with a **UIAccess token cloned from winlogon.exe** |
| `mtkDeviceProxy.exe` (x86) | USB bridge to the monitor (MediaTek vendor SCSI) | Service via `txBridge_spawnProxy("mtkDeviceProxy.exe")`, **no arguments** |
| `Conversion\Odyssey3DPlayer.exe` | 2D/SBS → 3D video player (CUDA) | Service: `"<hwnd> <isSBS> <cudaCores>"` (downloaded module) |
| `GameLauncher.Lib.dll` (UEVR based) | injects stereo into UE games ("Ultimate"/"Normal" tier) | Service on pipe `OH/1/1` (downloaded module) |
| LeiaSR Platform (`SRService.exe`, …) | eye tracking, weaving, lens control | separate install in `C:\Program Files\LeiaSR\Platform` (downloaded module) |

## 2. User-visible features
1. Game library: Registered / Supported / Upcoming / Recent, filters, search, favourites, game info, change exe path, unregister **[UI]**
2. Auto game scan for Steam, Epic, GOG and registry entries **[UI]**
3. Launch games in 3D through UEVR **[UI]**
4. Full-screen video → 3D conversion with a prompt (Standard 2D or Split/SBS), auto-convert, "don't show again" **[UI]+[TRAY]**. 2D conversion only on NVIDIA RTX 2080–5090 (CUDA), otherwise SBS only.
5. Six hotkeys: overlay, 3D on/off, depth −/+, pop-out −/+ **[UI]** (only stored and forwarded; handled in-game/player)
6. 3D cursor type, language (14), autorun **[UI]**
7. Guide: optimal position, distance (70 cm), angle, head movement, environment, dizziness **[UI]**
8. Device status popups (USB, firmware, PIP, pivot, cable/3D source, multi-monitor, primary display, UHD, GPU) **[UI]**
9. Updater for 7 modules (Hub, Player, ConversionModel, LeiaSR, GameLauncher, GameAssets, AIRuntimeLibs) **[TRAY]**
10. About with module versions **[TRAY]**

## 3. Settings files (`%USERPROFILE%\AppData\LocalLow\Samsung\Odyssey3DHubUI\SettingsData\`)

| Key | File | Default | Visibility | Effect |
|---|---|---|---|---|
| `CurrOverlayKey` … `Curr3DPopoutPosKey` (6) | SettingsInfo.json | Ctrl+Shift+1…6 | [UI] | hotkeys (max 3 keys; 0-9/A-Z/F1-12/arrows) |
| `Language` | SettingsInfo.json | en-US (reset = OS) | [UI] | UI language |
| `CursorType` | SettingsInfo.json | 0 | [UI] | 3D cursor prefab |
| `IsConvertVideoTo3D` | SettingsInfo.json | 1 | [UI][TRAY] | full-screen video detector |
| `IsAutoGameScan` | SettingsInfo.json | 1 | [UI] | scan on every UI show |
| `IsAutoRun` | SettingsInfo.json | 1 | [UI] | schtasks / Startup .lnk |
| `IsAutoConvert` | SettingsInfo.json | 0 | [UI][TRAY] | convert without asking |
| `IsStandardVideo` | SettingsInfo.json | 1 (0 = SBS) | [UI][TRAY] | conversion input type ("Auto (Standard)" only shown if the service reports GPU support) |
| `IsEULAConfirm`, `IsPNConfirm`, `IsConnectionSetupCompleted` | UserConsentData.json | – | wizard | **hard gate**: UI quits without EULA = Yes |
| `Proxy`, `KPIServerType` (2), `UpdateServerType` (3 prod, 2 qa, 1 dev), `UpdateServerEnv` (2 prod, 1 staging) | **DevConfig.json** | – | **[DEV]** | updater and telemetry back-ends |
| `MultipleDevicePopupShow`, `Multi3DPopupCount`, `IsFirstLaunch`, `Duid` | Service user.config | True/0/True/generated | [HIDDEN] | popup suppression, first-run flag, telemetry device id |
| VersionsInfo.json, PatchNoteInfo.json, AIRuntimeLibs.json | SettingsData | – | [HIDDEN] | updater state |
| `GamesData\UserGamesInfo.json` | – | – | [HIDDEN] | per-user game paths, favourites, last played |
| `StreamingAssets\GameInfo.json` | install dir | **not shipped** (downloaded GameAssets) | [HIDDEN] | game DB; the UI quits without it |
| `xfactor_dc=0.0128535`, `xfactor_a=0.00`, `show_left_view_when_not_tracking=no` | `C:\Program Files\LeiaSR\Platform\products\ET\player.ini` | written by the Launcher | **[HIDDEN]** | **eye-tracker tuning**, overwritten after every LeiaSR install |
| `InstallStatus` | `HKLM\SOFTWARE\Samsung\Odyssey3DHub` | Fresh Install / Upgrade | [HIDDEN] | patch-notes popup |

## 4. Hidden behaviours, switches and dev modes

| Item | Details |
|---|---|
| **Dev tool** | `Odyssey3DHubLauncher.exe --devtool`, or in the tray **About** dialog type **↑ ↑ ↓ ↓ ← → ← →** |
| Launcher CLI | `--service` (autostart, skips update check), `--update`, `--devtool`, `--setenv <APPDATA>` (act on another user profile) |
| Service CLI | `--standard` (non-admin autorun via .lnk) |
| Proxy CLI | none = production. `P2P`, `COMn [COMm]`, `UDP ip port [ip port]` = **monitor-simulator debug bridges** |
| Proxy debug mirror | every proxy log line as UDP to **127.0.0.1:9001** |
| UI device gate | UI kills itself unless the service reports status **0 (Normal)** or **10 (Multiple devices)** |
| UI auto-2D watchdog | every 500 ms: a foreign window larger than 960×540 px on the 3D monitor → `SrRenderModeHint.Force2D()` |
| Service lens bridge | SR system event **14 LensOn / 15 LensOff** → `txBridge_set3dFlag(32, 20, 1/0)` → bus `PC2MON:CMD:Set3dFlag` → SCSI `E9 61` |
| Device poll | proxy query → 1 s → device query → 1 s → power, until ready; then 8 monitor loops at 1 s. The proxy polls the monitor about every 65 ms (535 ms while disconnected) |
| Status codes | 0 Normal · 1 USB disconnected · 2 USB disc. realtime · 3 USB off by power · 4 not primary · 5/6 not native res · 7 not 3D source · 8 PIP · 9 FW updating · 10 multiple devices · 11/12 pivot · 13 GPU not supported |
| ESC | global low-level keyboard hook stops 3D video playback |
| Idle / timeouts | UI idle after 30 s; launch popup 90 s; status dialogs 10 s; 60 fps cap |
| Window rules | UI always centred on display 0, so the 3D monitor must be the primary display |
| Updater | `https://samsunghive.com/api/ext/{dev/|qa/|}download/latest?app=Odyssey3DHub&module=…` with header `X-API-Key: default-external-api-key-12345`. Checks SHA-256 and the Authenticode signer ("Samsung Electronics" / "Leia, Inc.") |
| Telemetry | KPILogger.dll, service `25_PCSW_REA_HUB`. App launch/time, game title/time, conversion use, CPU/GPU/RAM/Windows specs, country, Duid. Any pipe client can inject events with `OH/5/12` |
| Image packs | `*.zip.enc` AES with **empty key/IV** in 1.6.1, so the feature is effectively dead |
| Dead code | `LeiaDebugGUI` compiled in but never wired; `RegisterHotKey` declared but never called; `GetCurrentSource` accepted by the proxy but never answered; `OH/6/15` parses the wrong field and always turns conversion on |

## 5. Interfaces you can drive (summary)

| Interface | Endpoint | Doc |
|---|---|---|
| Monitor control bus | `Local\p2pSharedMemory_LFD` etc., text commands | docs/re/01 §2–4 |
| USB vendor SCSI | `E9 60` status, `E9 61` set 3D | docs/re/01 §5 |
| Service pipe | `\\.\pipe\Odyssey3DHubPipe`, `OH/<group>/<cmd>/<payload>` | docs/re/02 §2.3 |
| UI ⇄ player | shared memory `O3H_MemoryMap` (+ mutex, events) | docs/re/03 §6.2 |
| SR runtime | lens hint, system events 14/15, eye tracking, weaver | docs/re/01 §7, docs/re/03 §8 |
| DDC/CI | MCCS 2.1: 10 12 14 16 18 1A 60 D6 DC … + MStar E3/F3 | docs/re/04 |

## 6. Refresh rate and 3D tuning: what actually limits it (docs/re/05, 06, 07)

| Layer | Finding | Lever |
|---|---|---|
| SR runtime / weaver | **No refresh cap.** `getMonitorRefreshRate` (fallback 60) only converts `setLatencyInFrames` → µs. The weaver never presents, and the runtime checks resolution, not Hz | use `setLatencyInFrames` + late latching at 120–165 Hz |
| Eye tracker (`SREyeTracker`, Samsung stereo UVC cam 04E8:20D7/20D8, 640×480/eye) | tuned for 60 Hz: `predictionTime_s=0.0156`, `cameraLatency_s=0.0207`, `maxPosFrequency=240` (in `ft_user.ini` for product **ET** = Odyssey 3D) | lower `predictionTime_s` at high Hz *(untested; hardware validation needed)* |
| Weaver config `products\ET\player.ini` | `xfactor_dc`, `xfactor_a` (Samsung forces 0.0128535 / 0.00), `show_left_view_when_not_tracking`, `pattern`, `serverViewOffset`, `filterWidth` | crosstalk/phase tuning per user |
| Samsung SBS player (`Odyssey3DPlayer` 1.5.0) | encrypted `conversion-config.json.bin`: **`app.max_fps: 0` (uncapped)**; `gui.enable: false` hides an ImGui debug UI | rate = source window present rate → swap interval (packed, unknown) |
| Samsung game mode (UEVR) | no frame caps in 127 profiles; UEVR "Uncap Framerate" option | game's own fps = 3D fps |
| Acer TrueGame | UE4 Geo-11 overrides force 1080p, VSync, **60 fps** (profile choice only) | OdySee profiles default to *no* cap |
| Monitor | 3D only at 3840×2160 with FreeSync on, HDR off (Samsung docs) | keep Windows at 165 Hz; hardware test pending |

Conclusion: high-refresh 3D/SBS is mainly about **not** inheriting 60 fps assumptions (profiles, tracker prediction) and about in-game weaving (Geo-11 / SBS mapper) instead of capture → re-present.

## 7. Knobs that exist but are never exposed **[SDK]**
In the SR plugin that ships with the Hub but is never called: **ACT mode** (anti-crosstalk), **static and dynamic crosstalk factors**, **latency / latency-in-frames**, **late latching**, weaver render-texture format. LeiaUnity defaults: IPD 63 mm, depthFactor 1, maxDisparity 10, viewer z 535.96 mm. Eye-tracker `xfactor_dc`/`xfactor_a` live in player.ini (above). These are the main levers for "getting the most out of the screen". OdySee should expose them in a future SR-SDK-based module (needs the Leia SDK headers, see docs/research/01).
