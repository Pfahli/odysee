# OdySee Hub: feature list and comparison with Samsung's Odyssey 3D Hub

**Status (2026-11-24):**
* ✅ built and tested on the dev PC (RTX 3080, 2× 4K, no Odyssey attached)
* 🧪 built, but needs testing on the Odyssey itself
* 🔜 planned

Samsung facts come from our reverse engineering of Odyssey 3D Hub 1.6.1, Odyssey 3D Player 1.5.0 and LeiaSR 1.36.4 (docs/05, docs/re/01–07). "No" means we found no such feature in their binaries, configs or UI.

## 1. Feature list

### 3D display control
| Feature | Status |
|---|---|
| 3D on/off through the monitor's own protocol (MTK bus / SCSI, decoded from Samsung's proxy) | 🧪 (validated against the real proxy, not yet with the monitor) |
| 3D through the LeiaSR lens hint (cooperative with SRService) | 🧪 |
| Watchdog: falls back to 2D if the hub dies | 🧪 |
| Global 3D hotkey, tray icon with flyout and OSD, close to tray | ✅ |
| Borderless modern UI, dark Fluent style | ✅ |

### 2D → 3D conversion (docs/11)
| Feature | Status |
|---|---|
| Real-time conversion of any monitor (desktop, games, video, browser), not just full-screen video | ✅ |
| All-GPU pipeline: capture, downscale and stereo synthesis on the GPU; only a 0.6 MB image goes to the model | ✅ |
| Output always at display refresh (60 fps measured), depth decoupled on its own thread | ✅ |
| Depth models, switchable:<br>• bundled: Depth Anything V2 Small (fp16 / int8 / q4f16), Video Depth Anything Small (streaming)<br>• in-hub download: Depth Anything V2 Base / Large (non-commercial)<br>• Samsung MDE large / small / tiny from your install | ✅ |
| In-hub model downloader from Hugging Face (git LFS) with SHA-256 checks and a licence dialog | ✅ |
| Measured quality/latency shown per model; one-click recommended settings for **games** (latency first) and **movies** (quality / stability first) | ✅ |
| Accuracy benchmark against Sintel ground-truth depth (OdySee.DepthBench) | ✅ |
| **AR glasses output** (XREAL, RayNeo, VITURE, Rokid, any SBS glasses): one click sets the glasses as full-SBS output | ✅ built · 🧪 on real glasses |
| **Virtual screen**: 3DoF anchored / follow screen in the room from head sensors, per-eye perspective, 6DoF eye position | ✅ shader + simulator · 🧪 real sensors |
| Model resolution choice (294p / 392p / 518p) | ✅ |
| Live depth strength and pop-out; swap eyes; cursor; vsync | ✅ |
| **Head-tracked look-around (optional):** the converted picture follows your head (motion parallax), from the Odyssey eye tracker | ✅ engine + simulator · 🧪 with the real eye tracker |
| Output formats: SBS, red/cyan anaglyph (test on any screen), depth map | ✅ |
| Preview window or full screen on any monitor, click-through, invisible to screen capture | ✅ |
| Output snapshot | ✅ |
| TensorRT for RTX: NVFP4 on RTX 50, FP8 on RTX 40, FP16/INT8 on RTX 30, auto-selected | 🔜 (SDK download needs an NVIDIA login) |
| Direct weaving to the Odyssey panel (LeiaSR weaver) | 🔜 |

### 3D Player (docs/14)
| Feature | Status |
|---|---|
| Plays SBS (half/full) and top-bottom videos directly; converts 2D videos with the depth AI; auto-detect from the file name / shape | ✅ |
| Any format Windows plays, hardware decoding, audio (Media Foundation Media Engine straight into the GPU pipeline) | ✅ |
| Window, full screen on any monitor or AR glasses (incl. the anchored virtual screen); SBS or anaglyph; repeat | ✅ |
| Drop zone, recent files, transport bar (seek, ±10 s, volume, mute), keyboard shortcuts | ✅ |

### Interface
| Feature | Status |
|---|---|
| Icons for every page and card; explanations hidden behind the **?** button; live pipeline diagram; drawn format tiles | ✅ |

### Picture and brightness
| Feature | Status |
|---|---|
| Brightness slider integrated with Windows (WMI brightness + DDC/CI), tray flyout, OSD | 🧪 (DDC path untested on the Odyssey) |
| Picture mode tiles with icons (Standard / Mixed / Movie / Games) | 🧪 |
| DDC/CI console (any VCP code) | ✅ (CLI) |

### Eye tracking and weaving
| Feature | Status |
|---|---|
| SR tuning: player.ini / ft_user.ini (prediction time, camera latency, x-factor) with backup | ✅ |
| Pause/resume the SR eye tracker | ✅ |

### Camera and hand tracking (docs/10)
| Feature | Status |
|---|---|
| Live view of the Odyssey's stereo tracking camera (both eyes / left / right, snapshot) | ✅ (any UVC camera) · 🧪 Odyssey camera |
| Camera **while 3D and eye tracking keep running** (reads the tracker's shared frames) | 🧪 (reverse engineered + tested against a fake block) |
| Hand pointer: Quest-style point + pinch to click, drag, Ctrl+Alt+H | ✅ engine + simulator |
| Camera hand model (MediaPipe on DirectML, 5–8 ms) | ✅ runs · 🧪 real-hand accuracy |
| **Gesture profiles** linked to programs (auto-switch with the foreground app); bindings to functions, **any key combination** or text; hand-model tiles that illustrate each gesture | ✅ |
| Adjustable hold time (one hand, both hands, per gesture) and an optional lower-right indicator: hand illustration in a ring that fills until the hold is detected, then ✓ + action | ✅ |
| **Air writing**: write words in the air with the index finger, recognised offline by Windows handwriting recognition and typed | ✅ simulated strokes recognised · 🧪 real hands |
| **Gestures:**<br>• one hand: swipes, palm / fist / victory / thumbs holds<br>• **two hands:** pinch-zoom, twist-rotate, both palms, both fists<br>• bound to keys, media, Windows shortcuts or OdySee functions; configurable | ✅ recognizer + simulator · 🧪 real hands |

### AR glasses (docs/13)
| Feature | Status |
|---|---|
| Detection by EDID name, plus XREAL by USB | ✅ built · 🧪 EDID names |
| XREAL Air family: IMU over USB (open protocol, Mahony fusion), 3D/2D display-mode switch | ✅ built + unit-tested · 🧪 hardware |
| OpenTrack UDP input (6DoF: webcam face tracking; RayNeo / VITURE / Rokid / XREAL bridges) | ✅ tested with local packets |
| Hand tracking and gestures for glasses through a webcam | ✅ (same camera pipeline) |

### Games and automation
| Feature | Status |
|---|---|
| Game library scan (Steam, Epic, GOG…), Samsung game profile import | 🧪 (preview) |
| Per-game pipelines: Geo-11, ReShade, Samsung hub | 🧪 (preview) |
| Auto 3D per app (switch on/off with the foreground app) | ✅ |

### Developer and platform
| Feature | Status |
|---|---|
| Developer library (OdySee.Core, C# 9 / Unity compatible) and CLI `odysee` (probe, 3d, ddc, scsi, camera, tracker, srtune, …) | ✅ |
| Proxy emulator: develop without the monitor | ✅ |
| Self-tests: 65 automated tests | ✅ |
| Linux driver plan (docs/07) | 🔜 |
| One hub for all LeiaSR displays (generic SR display support) | 🧪 (display detection done) |

## 2. OdySee Hub vs Samsung Odyssey 3D Hub

| Area | Samsung Odyssey 3D Hub 1.6.1 | OdySee Hub |
|---|---|---|
| **What gets converted to 3D** | Full-screen **video** only, after a prompt (the full-screen video detector), plus supported games via its game launcher | **Anything** on any monitor: desktop, browser, games, video, windowed or full screen |
| **Head tracking in the conversion** | **No.** Its converter makes one fixed L/R pair; the conversion config has no head or eye settings. The eye tracker only steers the interlacing | **Optional look-around:** the converted image is re-rendered for your head position (motion parallax), vertical too, with recenter |
| **Depth models** | One family (MDE large/small/tiny), chosen automatically from the CUDA core count | 9 models to choose from: Samsung's MDE models, Depth Anything V2 Small/Base/Large, Video Depth Anything Small. Resolution choice and in-hub downloads |
| **Measured accuracy** | Not published | Benchmarked against Sintel ground truth. Samsung MDE large reaches AbsRel 0.302; DA-V2 Base has the best δ<1.25 (54 %) (docs/11) |
| **GPU requirement for 2D→3D** | NVIDIA RTX 2080–5090 whitelist (CUDA 12); other GPUs get SBS only | Any DirectX 12 GPU (DirectML): NVIDIA, AMD, Intel. TensorRT for RTX as an NVIDIA fast path is planned |
| **Inference engine** | ONNX Runtime + CUDA, `trt_convert:false` (no TensorRT) | ONNX Runtime + DirectML today; TensorRT for RTX with NVFP4/FP8/FP16 per GPU planned |
| **Pipeline** | Packed native DLLs: capture → CPU-side model I/O → warp/inpaint → GL → weaver | Desktop never leaves the GPU; depth decoupled; output at display refresh |
| **Depth / pop-out control** | Six hotkeys only (Ctrl+Shift+1…6); **no slider** in the UI; ranges hidden in the player | Live sliders for strength, pop-out and look-around, plus swap eyes, cursor, vsync |
| **Video player** | Plays SBS videos and converts full-screen 2D video (RTX 2080–5090 only); not a separate player page | Dedicated 3D Player: SBS / top-bottom / 2D → 3D, any Windows-playable format with audio, output to the Odyssey, any monitor or glasses (virtual screen), drop zone and transport controls |
| **Test without the Odyssey** | No | Anaglyph and depth-map views; preview window; snapshot |
| **Brightness** | Not in the Hub (monitor OSD) | Brightness slider tied to the Windows brightness controls, tray flyout and OSD |
| **Picture modes** | Not in the Hub | Picture mode tiles with icons |
| **Eye-tracker tuning** | Fixed: prediction tuned for 60 Hz (`predictionTime_s 0.0156`) and never exposed | Editable SR tuning (prediction, latency, x-factor) with backup; pause/resume tracker |
| **Tracking camera** | Never shown | Live camera view (also while 3D stays on), snapshot |
| **Hand tracking** | No. LeiaSR has a hand-tracking SDK, but it needs a Leap Motion device and has no Odyssey calibration | Camera-only hand pointer (point and pinch to click) **plus one- and two-hand gestures** with configurable actions, no extra hardware |
| **Hotkeys** | Six conversion hotkeys, stored and forwarded only; `RegisterHotKey` is declared but never called | Global hotkeys registered by the hub (3D toggle, hand pointer) |
| **Auto 3D per app** | No | Yes (process list, auto off) |
| **Refresh rate** | Player and tracker assume 60 Hz | No 60 Hz assumption in the converter (output follows the display); tracker prediction editable for 120–165 Hz *(to be validated)* |
| **Telemetry** | KPILogger: app use, game titles and times, conversion use, CPU/GPU/RAM, country, device ID sent to Samsung | None |
| **Accounts / online** | Updater talks to samsunghive.com (shared API key); EULA gate | Fully offline; no account, no EULA gate |
| **Elevation** | Launcher runs elevated at every logon (scheduled task) | Normal user; elevates only for tracker pause/resume and SR tuning writes |
| **Openness** | Closed, obfuscated (ConfuserEx, packed DLLs) | Source in git; documented protocol; developer library, CLI and emulator |
| **AR glasses** | Not supported | XREAL / RayNeo / VITURE / Rokid as 2D→3D output; virtual screen from head sensors (XREAL IMU, OpenTrack 6DoF) |
| **Other LeiaSR displays** | Odyssey only | Designed for all LeiaSR displays (generic SR display layer) |

### Where Samsung's Hub is still ahead (honest list)
* **Proven on the real device:** Samsung's 3D switching, weaving and conversion are shipped and validated on the Odyssey. Much of ours is 🧪 until it runs on the monitor.
* **Weaving the converted picture onto the panel:** Samsung's player does it today. Ours outputs SBS and needs the LeiaSR weaver integration (🔜).
* **Inpainting:** Samsung's pipeline has an inpaint stage that fills disocclusions. Ours stretches edge pixels (fine at moderate strength).
* **Game launcher:** Samsung has UEVR injection and per-game profiles shipped. Ours is a preview.
* **Localisation:** Samsung supports 14 languages; ours is English only.
