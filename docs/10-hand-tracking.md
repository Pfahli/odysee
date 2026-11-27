# Hand tracking: design and status

Goal: control the Windows cursor with the hand, the way Meta Quest hand tracking does it.
* **Point:** hold the hand up with index finger and thumb toward the camera. A ray from the hand (wrist/knuckle → index–thumb midpoint) aims the cursor.
* **Click:** tap index finger and thumb together (pinch). Pinch-and-hold = drag; a short double pinch = double click.

## What we have
| Piece | Status |
|---|---|
| Odyssey 3D stereo camera: Samsung UVC, VID 04E8 PID 20D7/20D8, one 1280×480 frame = left \| right 640×480, about 60 fps (docs/re/06 §3.1) | known (config files), not yet seen live |
| `OdySee.Core.Camera.MfCamera`: Media Foundation capture → BGRA frames, any UVC camera, no packages | ✅ verified with a local camera (30 fps, colour conversion checked against raw YUY2) |
| Camera page in OdySee Hub: live view, left/right eye, snapshot, pause/resume the SR eye tracker | ✅ (Odyssey camera untested) |
| LeiaSR runtime ships `SimulatedRealityHandTrackers.dll` (exports not yet analysed) | found |
| The SR eye tracker publishes camera frames in shared memory `Global\SREyetracker{Camera,RawCamera,InputCamera}` | found, format unknown |

## Leia's own hand tracking (checked 2026-11-24)
* The SR runtime (Samsung 1.36.4 and Acer 1.34.10) ships a full **HandTracker + GestureAnalyser SDK**: `SimulatedRealityHandTrackers.dll`, headers `sr/handtrackers_c.h`, `sense/handtracker/*` (hand poses, hand events) and `sense/gestureanalyser/*` with gestures **Tap, Swipe, Grab, Release**, plus a `gesturerecognizer` example.
* It is **not camera-based**: it is built on **Ultraleap's LeapC.dll** (Leap Motion controller, a separate USB IR hand-tracking device).
* Leap-to-display calibration (`Leap2DisplayTransform.yml`) exists only for products **AJ, AP, BF, BR** (displays sold with a Leap module). There is none for **ET** (Odyssey 3D), so on the Odyssey it does nothing out of the box.
* Options this opens:
  1. **With an Ultraleap Leap Motion Controller 2** in front of the Odyssey, Leia's hand tracker should work after adding a `products\ET\Leap2DisplayTransform.yml` (rotation + translation from Leap space to the display, from a simple calibration). The C API is small: `createHandTracker(ctx)`, `createHandPoseListener(tracker, cb)`, `createHandEventListener(tracker, cb)`.
  2. **Camera-only (no extra hardware)** with our own model (below). We can keep Leia's data model (hand pose / tap-grab events) so apps can use either source.

## Built so far (camera-only path)
* **`src/OdySee.Hands`** (no packages; references Core only):
  * `HandModel.cs`: 21 landmarks in MediaPipe order (Wrist … PinkyTip), handedness, `IHandLandmarkSource`. Any detector (our ONNX model later, Leia/Ultraleap if present) plugs in here.
  * `GestureEngine.cs`: the Quest-style pointer:
    * Aim point = midpoint of index knuckle (IndexMcp) and thumb base (ThumbCmc). It is stable, because it does not move when the fingertips pinch.
    * Pinch ratio = |thumb tip − index tip| / hand size (wrist → middle knuckle), so it works at any distance. Down below **0.28**, up above **0.42** (hysteresis).
    * Click stabilisation: the cursor freezes for 0.15 s when a pinch starts, and the position is rewound by 0.08 s so the click lands where you aimed, not where the pinch motion dragged it.
    * 1€ filter on the cursor (smoothing slider = min cutoff). Mirror on by default; the active region of the camera image (20 %…80 % × 15 %…70 %) maps to the whole virtual desktop.
    * States: NoHand → Arming (hand seen, short settle) → Pointing ↔ Pinching. Events: Move, Down, Up. Pinch-and-hold = drag.
  * `CursorOutput.cs`: `SendInputCursor` (absolute move over the whole virtual desktop, left down/up), `RecordingCursor` for tests, `HandPointer` that wires source → engine → output.
  * `SimulatedHand.cs`: synthetic hand poses for tests and the simulator.
* **Hub, Camera page → Hand pointer card:**
  * Source: Off / Simulator / Camera hand model (needs the model, below).
  * "Control the real cursor" switch, also toggled globally with **Ctrl+Alt+H**.
  * Mirror, pinch sensitivity and smoothing sliders.
  * The overlay draws bones, joints, the aim ring, the pinch ratio and a mini screen map showing where the cursor would go.
  * `OdySeeHub.exe --hand-sim` opens the Camera page with the simulator selected.
* **Simulator:** move the mouse over the camera view = hand position; hold the left button = pinch. Screenshot: `design/screenshots/10-hand-pointer.png`.
* **Tests:** 9 gesture tests in SelfTest (pinch hysteresis, scale invariance, freeze/rewind on click, mirror, drag, hand loss releases the button).

## Gestures (added 2026-11-24): one and two hands
Code: `OdySee.Hands/Gestures.cs`; hub page **Gestures**. Screenshots: `design/screenshots/15-two-hand-gesture.png`, `16-gestures-page.png`.

**Poses** (`HandPoseClassifier`; scale-free ratios, any distance):
* A finger is extended when |tip − wrist| > 1.15 · |PIP − wrist|.
* The thumb is extended when |thumb tip − index knuckle| > 0.55 · hand size.
* Pinch = pinch ratio below the threshold **and** the index not curled in (otherwise a fist would look like a pinch).
* Poses recognised: Open, Fist, Point, Victory, Thumbs up, Thumbs down (thumb tip clearly above / below the index knuckle), Pinch.

**Gestures** (`GestureRecognizer`):

| Gesture | Rule | Default action |
|---|---|---|
| Swipe left / right | open palm moves > 0.16 of the image width within 0.4 s and mostly horizontally; mirrored for a user-facing camera | Next (→) / Previous (←) |
| Swipe up / down | same, vertically | Volume up / down |
| Open palm hold | palm still (< 0.05 drift) for 0.8 s; fires once, re-arms on a new pose | Play/pause (media key) |
| Fist hold | | Mute |
| Victory ✌ hold | | OdySee: 3D on/off |
| Thumbs up / down hold | | — |
| **Both hands pinch, pull apart / push together** | grip distance changes by 15 % per step (repeatable) | Zoom in / out (Ctrl + wheel) |
| **Both hands pinch, twist** | 20° per step (repeatable) | — |
| **Both palms hold** | 1.0 s | Show desktop (Win+D) |
| **Both fists hold** | 1.0 s | OdySee: 2D→3D conversion on/off |

* **Other rules:** a 0.7 s cooldown applies per gesture. While two hands are engaged (`TwoHandActive`) the hand pointer gets no input, so a two-hand pinch never clicks or drags.
* **Actions** (`GestureActionExecutor`, SendInput):
  * keys: arrows, Page Up/Down, Space, Esc, Enter;
  * media keys: play/pause, next/previous track, volume, mute;
  * mouse wheel: scroll, plus zoom (Ctrl + wheel);
  * Windows shortcuts: Alt+Tab, Win+D, Win+Tab, browser back/forward;
  * OdySee functions: 3D on/off, 2D→3D on/off, hand cursor on/off.
* **Hub page:**
  * the **Run gesture actions** switch (off by default; poses and recognised gestures are shown either way);
  * a live pose readout and the last gesture;
  * one action picker per gesture, saved in `hub.json` (`GesturesEnabled`, `GestureBindings`), with Reset to defaults;
  * the **simulator**: pose picker, and a mirrored second hand (hold the button and move left/right to zoom).
  * `OdySeeHub.exe --gesture-demo` starts it.
* **Tests:** 14 SelfTest cases (79 total):
  * every pose, including a small/far hand;
  * swipes with and without mirroring, swipe up;
  * a slow drift is not a swipe;
  * hold fires exactly once and re-arms;
  * two-hand zoom in/out with the pointer suppressed;
  * twist → rotate without zoom;
  * both palms and both fists;
  * bindings round-trip; actions in dry-run mode.
* **Verified:** with simulated hands only. The thresholds will need tuning on real camera data.

### Profiles, key combinations, illustrations (added 2026-11-24)
**Bindings:**
* Every gesture can be bound to:
  * an OdySee function: 3D, 2D→3D, hand cursor, air writing;
  * a media/system action;
  * **any key combination** (`KeyCombo`: "Ctrl+Shift+S", "Alt+F4", "Win+Shift+S", "F5", "MediaPlay", …), validated as you type;
  * **text to type** (Unicode SendInput, independent of the keyboard layout).
* Stored as "Action|argument".

**Profiles** (`GestureProfile`):
* Named binding sets, saved in hub.json.
* A profile can be **linked to programs** (process names, or "+ Foreground app" picks one after 3 s). With "switch automatically" on, the profile of the program in front is used, otherwise the default (unlinked) profile. The active profile is shown on the page and logged.
* Starter profiles:
  * **Video players** (vlc, mpc-hc64, PotPlayer, mpv): swipes = seek, palm = Space, thumbs up = F;
  * **Web browser** (chrome, msedge, firefox, brave, opera): swipes = forward/back, up/down = page up/down, thumbs up/down = Ctrl+T / Ctrl+W.

**Illustrations:** each binding row shows a tile with the hand model in the gesture's pose: `SimulatedHand.CreatePose` drawn as a skeleton, with arrows for swipes, ⏱ for holds, and two hands plus ⟵⟶ / ⟳ for two-hand gestures. Screenshot `design/screenshots/17-gesture-bindings.png`.

### Anatomical hand model for previews and the simulator (added 2026-11-24)
* **The model** (`HandKinematics`): forward kinematics of a right hand, palm facing the viewer, in hand lengths (HL = wrist crease → middle fingertip), after adult anthropometric averages.

  | Part | Proportion (HL) |
  |---|---|
  | Knuckle span | ~0.33 |
  | Index phalanges | 0.215 / 0.128 / 0.098 |
  | Middle phalanges | 0.24 / 0.15 / 0.105 |
  | Ring phalanges | 0.226 / 0.142 / 0.10 |
  | Little-finger phalanges | 0.178 / 0.104 / 0.09 |
  | Thumb metacarpal / phalanges | 0.235 / 0.168 / 0.128 |
  | Finger widths | 0.08–0.11 |

  * Each finger bends in its own plane (palm direction × palm normal), with splay and MCP/PIP/DIP flexion per pose. The thumb has its own plane bending towards the palm.
  * Pinch closes the thumb on the index tip; thumbs-down is the thumbs-up hand rolled 180°.
  * Output: the 21 MediaPipe landmarks (image coordinates, z towards the camera).
* **Rendering** (`HandArt`): a solid silhouette. The palm polygon plus tapered finger capsules with real widths, painted far-to-near, so curled fingers lie in front of the palm. Used for the gesture tiles and the lower-right indicator.
* **Pose sheet:** `OdySeeHub.exe --render-hands file.png` renders every pose and runs the classifier on it (`design/screenshots/20-hand-model.png`, all 7 ✓).
* **The realistic hand exposed two classifier weaknesses**, now fixed:
  * A real thumbs-up thumb sticks up only ~0.2 HL above the fist, and a real fist's thumb crosses low over the fingers. "Thumb extended" is now *straight* (chord / bent path > 0.9) **and** away from the index knuckle (> 0.35 hand size).
  * Thumbs up/down is now judged by a mostly vertical thumb direction, instead of the tip height alone.
* **Tests:** `SimulatedHand.CreatePose` now uses this model, so all gesture tests (poses, swipes, holds, two-hand zoom/rotate, air writing) run on realistic hand geometry. All 101 pass.

### Hold timer and gesture indicator (added 2026-11-24)
* **Hold time:** how long a pose must be held still before it counts.
  * Two sliders: **one hand** (default 0.8 s) and **both hands** (default 1.0 s), range 0.2–3 s.
  * Each hold gesture can override it in its binding row (a seconds field; empty = general value).
  * Stored in hub.json (`GestureHoldTime`, `GestureTwoHandHoldTime`, `GestureHoldTimes`).
* **Progress:** `GestureRecognizer.Pending` / `PendingProgress` report the hold in progress (0…1). An open palm only counts as pending after ~0.25 s of stillness, so swipes don't flash it.
* **Indicator** (optional, on by default; `GestureIndicator` window):
  * Lower-right corner of the work area. Shows the gesture's hand-model tile **inside a ring that fills up** until the hold time is reached, plus the gesture name and the bound action.
  * When the gesture fires: full ring, ✓ and "detected", then it fades out after 1.3 s. It disappears 0.35 s after the pose is released.
  * Swipes and two-hand gestures show the ✓ directly.
  * Click-through, never takes focus (WS_EX_TRANSPARENT | LAYERED | TOOLWINDOW | NOACTIVATE).
* **Tests:** with a 1.5 s hold time, progress is 50 % at 0.75 s and it fires at 1.5 s; a per-gesture override (fist 0.3 s) applies; two-hand progress is reported. Screenshot `design/screenshots/19-gesture-indicator.png` (half-filled ring, then ✓). Demo switches: `--sim-pose N --hold S`.

### Air writing (added 2026-11-24)
* **How you write:** with the index finger in the air, like handwriting input on a phone (`AirWriter`).
  * Pen down while **only the index finger** is stretched out (Point pose); any other pose lifts the pen.
  * The fingertip is smoothed with a 1€ filter and mirrored for a user-facing camera.
  * After **1 s without writing** the strokes form a word.
* **Recognition** (`WindowsInkRecognizer`):
  * Uses the handwriting recognizers **built into Windows** (Tablet PC ink platform, `InkObj.dll`, late-bound COM: `msinkaut.InkObject` → `CreateStroke` → `msinkaut.InkRecognizerContext` → `Recognize` → alternates). Offline, any installed handwriting language; this PC has German + German (Switzerland).
  * Strokes are scaled to ~12 mm letter height in HIMETRIC.
  * The best match is typed into the app in front (optional space). Up to 4 alternates appear as buttons that replace the typed word.
* **Controls:** checkbox on the Gestures page, **Ctrl+Alt+W**, or a gesture bound to "air writing on/off". While writing, the pointer and other gesture actions pause. The simulator has a "Point (button = write)" pose.
* **Test:** "HI" written as four simulated fingertip strokes is recognised as `HI` by the Windows recognizer (SelfTest).

## Camera hand model (added 2026-11-24)
* **`src/OdySee.Hands.Onnx/MediaPipeHandSource`**: the MediaPipe two-stage pipeline on ONNX Runtime:
  1. **Palm detector** (input 1×192×192×3 RGB 0..1, outputs 2016×18 box/keypoint deltas and 2016 scores; SSD anchors 24×24×2 + 12×12×6). The image is letterboxed, then sigmoid → threshold 0.6 → NMS (IoU 0.3).
  2. **Hand ROI**: rotate so wrist → middle-finger knuckle points up, take the bounding box of the 7 palm keypoints, shift it 0.4 × height towards the fingers, and make it a square of 3 × the long side.
  3. **Landmark model** (input 1×224×224×3, sampled straight from the camera frame through the rotated ROI with bilinear filtering). Outputs `Identity` = 21×(x,y,z) in ROI pixels, `Identity_1` = hand presence, `Identity_2` = handedness (assumes a selfie image, so it is flipped), `Identity_3` = world landmarks (unused).
  4. **Tracking**: the next frame's ROI comes from the landmarks (shift −0.1, side × 2.0), so the palm detector only runs when no hand is tracked.
* Stereo frames (width ≥ 2.4 × height, e.g. Odyssey 1280×480): only the left eye is analysed, and the hub switches the view to "Left" so the overlay lines up.
* **Speed** (this PC): 5–8 ms per frame on **DirectML** using the `DirectML.dll` that ships with Windows (the 202 MB Microsoft.AI.DirectML package is not needed); about 7 ms on CPU.
* Hub: Source "Camera hand model" loads the model and runs it on the newest camera frame. Frames that arrive while it is busy are skipped. `OdySeeHub.exe --hand-model` opens the page, selects the model and starts the first camera. The real left button is always released when the source changes, cursor control is switched off or the app closes.
* **Not verified yet with a real hand.** On this PC the only camera (a virtual webcam with no phone attached) shows no hand, so only "0 hands" plus timing has been confirmed.

## Camera frames while eye tracking runs (added 2026-11-24)
The SR Eye Tracker owns the USB camera, but it **publishes every frame set in shared memory** for the rest of the SR system. Reading that block gives hand tracking the camera **while 3D and eye tracking keep running**.

Reverse engineered from `SimulatedRealityCameras.dll` 1.36.4 (`SR::SharedMemoryCamera`: the constructor at 0x180001300, the thread loop at vtable slot 9 = 0x180015710):
| Object | Use |
|---|---|
| `GlobalSREyetrackerCamera` | Section, 0x7E90400 bytes (~127 MB). Clients open it with `FILE_MAP_READ`. Also `…InputCamera` and `…RawCamera` variants. |
| `GlobalSREyetrackerCameraMutex` | Held by the writer while it updates and by a reader while it copies |
| `GlobalSREyetrackerCameraEvent` | Signalled per new frame set |

Block layout:
```
+0      u8   count                 images in this set (stereo: 2; index = streamId)
+1      count × [ header 0x38 | pixels ]
          +0x00 u64 frameId   +0x08 u64 time   +0x20 rows   +0x28 cols   +0x30 OpenCV type
          +0x38 rows·cols·elemSize bytes (continuous; elemSize from the type: channels × depth bytes)
```
Leia's reader waits for the event, locks the mutex, deep-copies each image into a `cv::Mat` and hands it to the listeners.

**Our reader** (`OdySee.Core.Camera.SrTrackerCamera`, read-only):
* Polls the first frameId every 4 ms instead of waiting on the event, so it can never take a wake-up away from SRService if the event is auto-reset.
* Copies only when the frameId changes, under the mutex with a 20 ms timeout. Without mutex access it checks the frameId before and after the copy instead.
* Equal-height images go side by side (left | right), the same shape as the USB view, so the hand model, eye selection and overlay work unchanged. 8-bit 1/3/4-channel and 16-bit images are converted to BGRA.
* Hub: the camera list shows **"[Odyssey tracker · shared] 3D and eye tracking stay on"** first whenever the section exists. It needs no admin rights and does not pause the tracker. CLI: `odysee camera list` shows `[shared]` (or why it is missing); `odysee camera fps shared` and `odysee camera snap shared` use it.
* Tests: SelfTest writes a fake block in this layout (local section plus mutex) and checks the decode, the side-by-side placement, new-id-only delivery and that the reader respects the writer's mutex (6 tests).
* **Not verified on real hardware yet:**
  * the actual image format (grey IR or colour, one or both eyes);
  * the frame rate;
  * whether the tracker publishes all the time or only while an SR app is running;
  * whether the section's security allows a normal user process to read it.
  If it is unavailable, the hub falls back to the USB camera with the tracker paused.
* Fallback idea if the section is not readable: the official SR API `createCamera(SRContext)` + `createVideoListener(camera, cb)` (`sr/cameras_c.h`). For normal apps it goes through SRService (a `CameraProxy`, a remote camera) and delivers `SR_videoFrame` {frameId, time, streamId, channels, height, width, cvType, …, data}.

### Setup (local, not in git)
Built only if these exist; otherwise the hub compiles without the model (`HAS_ONNX` not defined):
| File | Source | Size |
|---|---|---|
| `downloads/handtracking/pkg/ort-dml.nupkg` → `x-dml/` | nuget.org Microsoft.ML.OnnxRuntime.DirectML 1.24.4 | 12.5 MB |
| `downloads/handtracking/pkg/ort-managed.nupkg` → `x-man/` | nuget.org Microsoft.ML.OnnxRuntime.Managed 1.24.4 | 0.6 MB |
| `downloads/handtracking/pkg/tensors.nupkg` → `x-tensors/` | nuget.org System.Numerics.Tensors 9.0.0 (a dependency of the managed package) | 0.45 MB |
| `downloads/handtracking/models/palm_detection_mediapipe_2023feb.onnx` | huggingface.co/opencv/palm_detection_mediapipe (Apache-2.0) | 3.9 MB |
| `downloads/handtracking/models/handpose_estimation_mediapipe_2023feb.onnx` | huggingface.co/opencv/handpose_estimation_mediapipe (Apache-2.0) | 4.1 MB |

Unzip each .nupkg into the matching `x-*` folder. The project copies the native DLLs and the models next to the app.

## Still missing
* Real-hand validation on a camera, then tuning (pinch thresholds on real data, ROI parameters for close-up hands).
* Check the shared tracker frames on the Odyssey: format, frame rate, access rights.
* Stereo depth (step 3). The 2D pointer works without it.
* IR images: if the Odyssey camera is near-infrared, check whether the RGB-trained models still detect hands (grey input is replicated into all three channels).

## Plan
1. **Frame source without stopping 3D.** Decode the `Global\SREyetrackerCamera` shared-memory layout (map it read-only while the tracker runs; header with size/format/counter). Fallback: open the UVC camera directly when the tracker is paused.
2. **Check Leia's hand tracker first.** RE `SimulatedRealityHandTrackers.dll` (C-ABI shims like the face trackers: `createHandTracker`, listeners?). If it provides hand joints, use them directly. It is calibrated to the same camera.
3. **Otherwise run our own model.** A 21-point hand-landmark model (MediaPipe-style, Apache-2.0) through ONNX Runtime with DirectML on the left and right images. Stereo triangulation of the joints gives real 3D positions in camera space (baseline from `calibration.yml` / eye-tracker data).
4. **Gesture layer.**
   * Ray: wrist → midpoint(index tip, thumb tip), intersected with the screen plane (screen size from SR `getPhysicalSize`, camera above the screen centre) → cursor.
   * Pinch: 3D distance index tip ↔ thumb tip < ~1.8 cm, with hysteresis (> 2.5 cm to release) and a 1-Euro filter on the ray to remove jitter.
   * Injection: `SendInput` (absolute mouse move + left down/up).
5. **Hub UI.** An enable switch, a dominant-hand choice, sensitivity, a click threshold, and an overlay showing the tracked hand on the Camera page.

## Open questions
* Is the camera NIR (IR illumination) or RGB? This affects which models work. IR images are grey and may need a model trained on IR or contrast normalisation.
* Field of view and focus range: the camera is tuned for faces at 40–100 cm. Hands closer to the screen may be outside the sharp range.
* Frame rate available to a second consumer while the eye tracker runs.

## Hardware test on the Odyssey 3D (real hands)
* **Works:** MediaPipe palm + landmark models on the Odyssey's IR stereo camera (1280×480, 60 fps, left eye used). The 21 points sit cleanly on fingers and joints; 3–4 ms per frame with DirectML on an RTX 3080.
* **IR image is very dim:** the camera runs with the short exposure the eye tracker needs. `AutoGain` stretches the levels (1st–99.5th percentile, gain up to 16×, gamma 0.75, smoothed over frames). With it, hands are clearly visible (gain ≈ 7–10×). Option in the hub: "Brighten the IR image".
* **ONNX Runtime failed to load in the hub** (`0x8007045A`, DLL initialisation failed). LeiaSR's folder ships the VC++ runtime 14.16, which the hub loaded first, and ORT 1.24 needs ≥ 14.40. The hub now preloads the system runtime at startup.
* **Shared tracker camera:** its section exists whenever the SR Eye Tracker service runs, but frames only flow while an SR app uses eye tracking (3D). The hub prefers it only when frames are arriving (`SrTrackerCamera.IsLive`); otherwise it opens the camera directly. This works while the tracker is idle; no pausing is needed.
* The hub log is also written to `%LOCALAPPDATA%\OdySee\hub.log`.
* **Hands while eye tracking runs (verified):** with the LeiaSR eye tracker active (`OdySeeHub --eyetrack --hand-model`), the hub picks the shared tracker camera automatically and tracks the hand on it, while LeiaSR keeps reporting the head position (~240 updates/s).
  * The tracker's frames are brighter: it drives its IR LEDs and exposure harder while tracking, so the gain is only 1.3–1.8×.
  * They already contain LeiaSR's face-tracking points (green).
  * The shared frames arrive at about 10 fps, compared with 60 fps directly. That is enough for gestures, but the pointer is slower.
