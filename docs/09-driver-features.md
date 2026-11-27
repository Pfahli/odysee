# OdySee Hub: driver app feature list (v0.2 target)

The "driver" is the always-running display app for the Odyssey 3D, with a path to other LeiaSR displays. Games come later (docs/08). Status: ✅ built, 🟡 built but not verified on hardware, 🔜 planned.

Design language: inspired by the official Odyssey 3D Hub but not a copy. Dark graphite surfaces, **cyan accent (#00E5F0)** with a soft glow, large rounded cards, a left navigation rail, a live status strip, and subtle depth (layered shadows). Samsung's visual style is the reference; Samsung assets, logos and fonts are not used.

## 1. Dashboard
| Feature | Status |
|---|---|
| Hero card: display name, connection state, big **3D ON/OFF** toggle with the confirmed state | 🟡 |
| Status chips: USB link, proxy, 3D-capable input, PIP, pivot, firmware pending, SR runtime | 🟡 |
| "Why is 3D unavailable?" panel: plain-language blockers with fixes (cable, input, UHD, PIP, pivot) | 🟡 |
| Quick actions: toggle 3D, reconnect, open log | ✅ |

## 1b. 2D → 3D conversion (v0.4, docs/11-2d-to-3d.md)
| Feature | Status |
|---|---|
| Real-time conversion of any monitor: GPU capture → depth model → stereo shader, output at display refresh | ✅ |
| Depth models: Depth Anything V2 Small (open) and Samsung MDE large/small/tiny (from the user's install, decrypted in memory) | ✅ |
| Output: preview window or full screen on any monitor (click-through, invisible to capture); SBS / anaglyph / depth view | ✅ |
| Live depth strength, pop-out, swap eyes, cursor, vsync; output snapshot | ✅ |
| Optional head-tracked look-around (motion parallax) from the Odyssey eye tracker; simulator; recenter | ✅ engine · 🧪 real tracker |
| TensorRT for RTX backend (NVFP4 on RTX 50, FP8 on RTX 40, FP16/INT8 on RTX 30) | 🔜 (SDK download needs an NVIDIA login) |
| Weave to the Odyssey directly (LeiaSR weaver) | 🔜 |

## 2. 3D Display (customisable)
| Setting | Where it goes | Status |
|---|---|---|
| 3D control method: MTK 3D flag / SR lens hint / both | OdySee config | ✅ |
| Watchdog keep-alive (on/off, period, timeout): falls back to 2D if the hub dies | bus `wakeupWatchdog` | 🟡 |
| Global hotkey: toggle 3D | RegisterHotKey | ✅ |
| Auto-start the official MTK proxy | OdySee config | ✅ |
| Raw bus console (advanced) | bus | ✅ |

## 3. Picture (DDC/CI)
| Setting | VCP | Status |
|---|---|---|
| Brightness, contrast | 0x10, 0x12 | 🟡 |
| RGB gain | 0x16/18/1A | 🟡 |
| Input source, picture mode, colour preset | 0x60, 0xDC, 0x14 | 🟡 |
| Power | 0xD6 | 🟡 |
| Read-all / capability viewer | caps | ✅ |

### 3a. Brightness with Windows integration (v0.3)
| Feature | How | Status |
|---|---|---|
| Brightness slider on the Picture page, tray flyout and tray menu | `BrightnessService`: **DDC/CI VCP 0x10** for external monitors (the channel Windows 11's own external-monitor brightness setting uses) and **Windows WMI brightness** (`WmiMonitorBrightness[Methods]`) for built-in panels, e.g. SR laptops | 🟡 |
| Stays in sync with Windows Settings / monitor OSD buttons / other tools | polls every 3 s, never fights its own writes, logs "changed outside OdySee" | 🟡 |
| Brightness hotkeys (default Ctrl+Alt+PageUp / PageDown, auto-repeat, step configurable) | RegisterHotKey | ✅ |
| On-screen brightness indicator (fades out) | `BrightnessOsd` | ✅ |
| Target picker (prefers the Samsung DDC monitor = Odyssey) | EDID match of `\\.\DISPLAYn` | ✅ |

> Windows' own quick-settings brightness slider is backed by the WMI brightness provider, which exists only for built-in panels. Putting an external monitor *into* that slider would need a monitor filter driver. OdySee instead mirrors and drives the same hardware control (DDC/CI), so OdySee, Windows Settings (Windows 11 24H2+ for DDC/CI monitors) and the OSD stay consistent.

### 3b. Picture mode tiles (v0.3)
Icon tiles **Standard · Mixed · Movie · Games** (MCCS VCP 0xDC = 00/02/03/05, the values the Odyssey firmware advertises), on the Picture page and in the tray flyout. ✅ UI, 🟡 untested on the monitor.

## 4. Tracking & Weaving (new: tuning the official runtime files)
All writes keep a timestamped backup and need admin rights (one UAC prompt through `odysee srtune apply`).
| Setting | File / key | Default (Samsung) | Status |
|---|---|---|---|
| Crosstalk/phase correction `xfactor_dc`, `xfactor_a` | `LeiaSR\Platform\products\ET\player.ini` | 0.0128535 / 0.00 | 🟡 |
| Show left view when not tracking | same | no | 🟡 |
| Eye-tracker prediction time | tracker `ft_user.ini` `predictionTime_s` | 0.0156 (60 Hz-tuned) | 🟡 |
| Camera latency | `cameraLatency_s` | 0.0207 | 🟡 |
| Max pose frequency | `maxPosFrequency` | 240 | 🟡 |
| Refresh-rate presets: 60 / 120 / 144 / 165 Hz, filling suggested prediction values | computed | – | 🟡 (values unverified) |
| Restore Samsung defaults / restore backup | backups | – | ✅ |

## 5. Automation
| Feature | Status |
|---|---|
| Auto-3D per application (foreground rules), auto-off for other apps | ✅ |
| "Add current foreground app" helper | ✅ |
| Start with Windows (per-user Run key) | 🔜 |

## 6. Official Hub interop
| Feature | Status |
|---|---|
| View/edit the official `SettingsInfo.json` (hidden values included), push via `OH/4/11` | ✅ |
| Hidden-feature reference (dev tool Konami code, CLI flags) | ✅ (docs/05) |

## 7. Diagnostics
| Feature | Status |
|---|---|
| Live bus log + proxy UDP mirror | ✅ |
| Monitor identity (EDID) + SR runtime detection | ✅ |
| Software monitor emulator for development | ✅ |

## 7a. Tray (v0.3)
| Feature | Status |
|---|---|
| App icon (`src/OdySee.Hub/Assets/odysee.ico`, generated by `docs/design/tools/make-icon.ps1`) | ✅ |
| Tray icon with status badge: cyan = 3D on, white = connected 2D, orange = monitor not answering, grey = no proxy; tooltip with state + brightness | ✅ (not yet visually checked in the taskbar) |
| Left click: quick flyout (3D toggle, brightness slider, picture-mode tiles, open/quit); double click: open the hub | ✅ |
| Right click: dark menu (open, switch 3D, brightness presets, quit) | ✅ |
| Close to tray (default on, balloon hint once), start hidden in tray, `--minimized`, `--flyout` | ✅ |

## 7b. Camera (v0.3)
| Feature | Status |
|---|---|
| Live view of the Odyssey's stereo eye-tracking camera (auto-selected by VID 04E8 / PID 20D7·20D8), both eyes / left / right, FPS + format | ✅ capture verified with a local camera; 🟡 Odyssey camera untested |
| Snapshot to `Pictures\OdySee\camera-*.png` | ✅ |
| Pause/resume the LeiaSR "SR Eye Tracker" service while viewing (one UAC prompt each) | 🟡 |
| CLI `odysee camera list|probe|snap|fps`, `odysee tracker status|pause|resume` | ✅ |
| Hand pointer (Quest-style point + pinch-to-click): gesture engine, SendInput, overlay, simulator, Ctrl+Alt+H; MediaPipe camera model on ONNX Runtime/DirectML (local download; real-hand test pending; docs/10-hand-tracking.md) | 🟡 |

## 7c. Window (v0.3)
Borderless window with its own minimise / maximise / close buttons (close = close-to-tray setting), native drag, snap and edge resize via WindowChrome. ✅

## 8. Settings / about
OdySee config file (`%APPDATA%\OdySee\hub.json`), theme accent colour, versions, links to the docs. 🟡

## Later (see docs/08)
Games library + Play in 3D (backend done), SBS player pipeline, Odyssey3DSDK SBS mapper, more display backends, Linux.
