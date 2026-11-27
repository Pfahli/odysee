# 3D Player and the simplified interface

## 3D Player (hub page "3D Player")
Plays video files in 3D on the Odyssey, on glasses or in a window. Screenshot: `design/screenshots/21-3d-player.png`.

| Input | What happens |
|---|---|
| **Side by side** (half or full SBS) | Each eye takes its half; no AI needed |
| **Top / bottom** (over-under) | Each eye takes its half; no AI needed |
| **2D** | The depth AI converts it, with the same model and resolution as the 2D → 3D page |
| **Auto** | Detected from the file name (`_SBS`, `HSBS`, `3D-SBS`, `_TB`, `OU`, `side-by-side` …) and from the frame shape (≥ 3.2:1 = full SBS) |

**How it works:**
* **Decoding:** Media Foundation **Media Engine** in frame-server mode (`MediaFilePlayer`, raw COM).
  * It handles any format Windows can play, with hardware decoding and **audio**.
  * Each new frame is copied by the engine straight into the converter's D3D11 texture (`TransferVideoFrame`), on a video-capable, multithread-protected device that shares a DXGI device manager.
* **Pipeline:** the rest is the 2D → 3D pipeline:
  * stereo shader, SBS / anaglyph output;
  * the 3D effect settings, look-around and **the glasses' virtual screen** (play a movie on a screen fixed in the room).
* **Letterboxing:** keeps the content aspect ratio. On half-SBS displays (16:9 total, e.g. the Odyssey) each eye is stretched back to full width; on full-SBS (32:9 glasses) it is not.
* **Page controls:**
  * the **drop zone** (drag a file in) or **Open video**, plus recent files;
  * **format tiles** with layout icons;
  * **Show on**: a window, or full screen on any monitor or glasses; 3D SBS or red/cyan anaglyph; **Repeat**;
  * a **transport bar**: −10 s, play/pause, +10 s, stop, a position slider (click to seek), time, mute, volume.
* **Keyboard in the player window:** Space pause · ← / → 10 s · ↑ / ↓ volume · M mute · Esc close.

**Tests** (local test clips encoded from Sintel frames with the Media Foundation SinkWriter, H.264):
* a 2D clip (1024×436) and a full-SBS clip (2048×436, 12 px synthetic disparity);
* the first SBS clip made its disparity by shifting the right eye, which left a 12 px black strip at the right edge (and overlapped the left eye). On the Odyssey that looked like a black border. It was replaced by `sintel_alley_clean_SBS.mp4` (both eyes cropped, same disparity, no strip) and `frame_test_SBS.mp4` (3840×1080, red/green border per eye, centre cross) for checking edges;
* **Odyssey 3D hardware:** full screen at 3840×2160 the player hands its window to Samsung's weaver automatically; letterbox bars measured symmetric (262 px for 2.35:1);
* both play at their 24 fps; the 2D clip goes through the AI (19 fps depth), the SBS clip skips it (60 fps output);
* seek, pause and loop work; file-name detection picks the right layout;
* hub end to end: `OdySeeHub.exe --play <file>` played to the end and updated "Recent".

## Simplified interface
* **Icons everywhere:** every navigation entry and card title has a Segoe Fluent icon:

  | Page | Icon |
  |---|---|
  | Dashboard | home |
  | 3D Display | monitor |
  | 2D → 3D | cube |
  | 3D Player | play |
  | Picture | palette |
  | Tracking | eye |
  | Camera | camera |
  | Gestures | touch hand |
  | AR glasses | headset |
  | Automation | switch |
  | Games | gamepad |
  | Tools | wrench |
  | Official Hub | external link |
  | Diagnostics | pulse |

  Emoji were tested and do not render in WPF here, so only Fluent glyphs are used.
* **Explanations on demand:** 17 long description texts are now the `Explain` style, **hidden by default**. The **?** button in the title bar shows or hides them (saved). Controls keep short tooltips.
* **Visuals instead of paragraphs:**
  * the 2D → 3D page shows a **live pipeline** (Picture in → Depth AI → 3D out) with resolution, fps and ms under each step;
  * the player uses drawn layout tiles (one frame, L|R, top/bottom);
  * gestures use hand-model tiles.
* **Shorter texts:**
  * the recommendations show only the picks ("Games: … / Movies: …"), with the reasons as a tooltip;
  * gesture checkboxes are short, with details in tooltips;
  * the glasses' hand-tracking note is an explanation.
* **Debug helpers:** `--render-glyphs <png> <codes>` renders icon candidates; `--render-hands <png>` renders the hand model.

## Apps and settings (hub structure)
The hub now separates **what you use** from **how it is set up**. Screenshots: `design/screenshots/24`–`27`.

* **Home = app overview** (`24-home-app-overview.png`): large tiles with icon, one-line purpose and **live status**, refreshed every 1.5 s:

  | Tile | Status shown |
  |---|---|
  | 3D Player | Playing / Ready |
  | 2D → 3D | Running / Off |
  | Games | — |
  | Gestures | On / Off |
  | Camera | Live / Off |
  | AR glasses | e.g. "XREAL Air connected" (USB detection) |
  | 3D Display | 3D on / off |
  | Settings | — |

  Below the tiles are the 3D on/off hero and the device status, as before.
* **Navigation in two modes:**
  * **Apps:** Home, 3D Player, 2D → 3D, Games, Gestures, Camera.
  * **Settings** (⚙ button at the bottom of the rail; "Back to apps" returns): 3D Display, Picture, Tracking & Weaving, AR glasses, Depth models, Gesture profiles, Automation, Tools, Official Hub, Diagnostics.
  * Opening a page from anywhere (tile, link, `--page`) switches the rail to its group.
* **Mixed pages split:**
  * **2D → 3D:** the app page keeps start, source/model, the live 3D effect and the pipeline. **Depth models** (Settings) holds head tracking and model downloads.
  * **Gestures:** the app page keeps run/indicator/hold time, the live status and air writing. **Gesture profiles** (Settings) holds profiles, bindings and the simulator.
  * Each app page has a ⚙ button to its settings ("Models", "Profiles & bindings"), and each settings page has an "Open …" button back.

## Rigged hand model
Gesture illustrations, the gesture indicator and `--render-hands` use a **real rigged hand**, the W3C Immersive Web **generic-hand** glTF from webxr-input-profiles (MIT, © 2019 Amazon). It is bundled in `assets/handmodel` with its licence and replaces the hand drawn by OdySee. Screenshot: `23-rigged-hand.png`.

* **Loader** (`RiggedHand`): reads the GLB (JSON + BIN chunks), the 25-joint WebXR/OpenXR skeleton and the inverse bind matrices. The mesh has 1,360 vertices with 4 weights each.
* **Retargeting:** the 21 tracked landmarks drive the skeleton.
  * The palm is rigid.
  * Each finger bone turns to the tracked bone direction but keeps the model's length, so the mesh never stretches.
  * Twist reference: the palm's lateral axis for the fingers, the palm normal for the thumb.
* **Skinning:** linear blend on the CPU, rendered in a lit WPF `Viewport3D`.
* **Handedness from geometry** (`HandChirality`): tracker labels are often mirrored (MediaPipe assumes a selfie image). OdySee picks the left or right mesh from the way the fingers flex; the label only decides for a perfectly flat hand. This fixed fingers bending backwards.
* **Tests:** model load, finger direction and bone length, and the chirality of every pose for both hands.
