# AR glasses: XREAL, RayNeo, VITURE, Rokid and other SBS glasses

**Hub page:** "AR glasses". **Code:** `src/OdySee.Core/Glasses/*`, and the virtual screen in `OdySee.Convert/StereoConverter`. **Screenshot:** `design/screenshots/18-ar-glasses.png`.

**Status:**
* Everything below is built and unit-tested.
* **XREAL Air tested on hardware (IMU only).** With a real XREAL Air (PID `0x0424`) on USB, `odysee glasses` shows:
  * HID interfaces 3–6; the IMU start command is acknowledged;
  * reports at **1000 Hz**, gyro scale 4000/2²⁴ (±2000 °/s), accel 32/2²⁴ g, |a| ≈ 1 g at rest — the parser layout matches;
  * fusion and recentering work, with drift ≈ 0.04 °/s after calibration.
* **Axes verified while worn:** left = +yaw, up = +pitch, tilt gives roll; no cross-talk between axes.
* **Gyro bias:** a calibration done while the glasses were worn learned head motion as bias (1.3–2 °/s yaw drift). Fixes:
  * calibration restarts on motion and finishes after 4 s at the latest;
  * the bias is re-estimated whenever the sensor is steady (time constant 3 s; corrections only up to 2.3 °/s, so real head turns are kept).
  * On hardware: no measurable drift over 20 s afterwards.
* **Not yet verified:** display-mode switching and real 3D output. The glasses had no video link (Windows showed no third monitor), probably because the port has no DisplayPort Alt-Mode.
* **Probe:** `odysee glasses [seconds]` (live yaw/pitch/roll, recenters after 5 s), `odysee glasses raw 3` (raw IMU packets), `odysee glasses mode 3` (3D SBS).

## How glasses show 3D
* USB-C (DisplayPort alt-mode) glasses appear as a monitor.
* In their **3D mode** they expect **full side-by-side**: 3840×1080 (some models 3840×1200), one 1920×1080 image per eye.
* OdySee's 2D → 3D output fills a display with one view per half. On a 3840-wide glasses display that is one full-resolution view per eye. On a 1920-wide (half-SBS) display each view is squeezed, which is what half-SBS displays expect.
* **"Use glasses for 2D → 3D"** sets the output to the glasses' monitor (full screen, SBS format). It captures a different monitor when one exists.

| Glasses | Detection | 3D mode | Head sensors |
|---|---|---|---|
| **XREAL Air / Air 2 / Air 2 Pro / Air 2 Ultra** | EDID name (xreal / nreal); USB VID `0x3318`, PIDs `0x0424`, `0x0428`, `0x0432`, `0x0426` | OdySee can switch it over USB (MCU cmd `0x08`: 3 = SBS 60 Hz, 1 = 2D) or the user holds brightness-up | **Open protocol, read directly** (3DoF) |
| XREAL One / One Pro | EDID name | glasses menu; disable its own anchor/stabiliser | vendor firmware; use OpenTrack |
| RayNeo Air 2 / 2s / 3s / Pro | EDID name (rayneo / nxtwear / tcl) | 3D button / menu | closed vendor SDK → OpenTrack UDP |
| VITURE One / Pro / Luma | EDID name | 3D button | closed vendor SDK → OpenTrack UDP |
| Rokid Max / Air | EDID name; USB VID `0x04d2` | settings | closed vendor SDK → OpenTrack UDP |
| Any other SBS glasses | pick the monitor manually | glasses' own switch | OpenTrack UDP |

The EDID name patterns are assumptions until checked on real units.

## XREAL Air over USB HID (`XrealAir`)
Protocol from the MIT-licensed reverse engineering in **ar-drivers-rs**, cross-checked with the XRLinuxDriver documentation:

* **Interfaces:** IMU on HID interface 3 (Air 2 Ultra: 2). MCU on interface 4 (Ultra: 0).
* **IMU command packet** (64 bytes):

  | Offset | Content |
  |---|---|
  | 0 | `0xAA` |
  | 1–4 | CRC-32 (zlib, reflected `0xEDB88320`) over bytes 5 … 5+len |
  | 5–6 | u16 len = data + 3 |
  | 7 | cmd |
  | 8… | data |

  **Start the stream: `0x19 [1]`**; stop: `0x19 [0]`. Config: `0x14` (length), `0x15` (chunks); not used yet.
* **MCU command packet:**

  | Offset | Content |
  |---|---|
  | 0 | `0xFD` |
  | 1–4 | CRC-32 |
  | 5–6 | u16 len = data + 17 |
  | 7–10 | u32 request id `0x1337` |
  | 11–14 | u32 timestamp |
  | 15–16 | u16 cmd |
  | 17–21 | 5 reserved bytes |
  | 22… | data |

  Commands: `0x07` = get display mode, `0x08` = set display mode, `0x15` = serial number.
* **Windows writes** are 65 bytes with report id 0 first. Reads also start with the report id.
* **IMU report** (after the report id): bytes 0–1 = `01 02`, then:

  | Offset | Content |
  |---|---|
  | 4 | u64 timestamp |
  | 12 | u16 gyro multiplier |
  | 14 | u32 gyro divisor |
  | 18 / 21 / 24 | gyro x, y, z (i24) |
  | 27 | u16 accel multiplier |
  | 29 | u32 accel divisor |
  | 33 / 36 / 39 | accel x, y, z (i24) |

  * value = raw × mul / div (gyro in °/s, accel in g).
  * Axes to RUB (x right, y up, z back): gyro (−x, z, y), accel (−x, z, y) × 9.81.
* **Fusion** (`OrientationFusion`, a Mahony filter):
  * gyro bias is averaged during the first second (keep still), and the start orientation comes from gravity;
  * gyro integration with accelerometer correction for pitch/roll; yaw is gyro-only (Recenter resets it).
  * The device's own calibration JSON (accel/gyro bias) is not read yet.

## OpenTrack UDP (`OpenTrackReceiver`): 6DoF and all other glasses
* **Packet:** 48 bytes = 6 little-endian doubles: x, y, z (cm), yaw, pitch, roll (degrees), port 4242 by default, 127.0.0.1.
* **Senders:**
  * **OpenTrack** (webcam face tracking with its neuralnet tracker, phones, IR clips) and AITrack;
  * the community bridges for XREAL, RayNeo, VITURE and Rokid that wrap the vendor SDKs.
* With position this is **6DoF**:
  * the Glasses page passes position to the virtual screen (eye position);
  * the 2D → 3D head-tracking card can use it for look-around (source "Head sensors from the AR glasses page").

## Virtual screen (2D → 3D with head sensors)
**Modes:**
* **Off:** the picture is locked to the glasses.
* **Anchored:** the converted 3D screen stays fixed in the room.
* **Follow:** anchored, but it re-centres smoothly (time constant 1.5 s).

**How it is drawn:**
1. In the stereo pixel shader each eye's pixel becomes a ray (from the glasses' FOV: diagonal → horizontal/vertical tangents for the eye's aspect ratio).
2. The ray is rotated by the head orientation and starts at the eye position (± IPD/2, plus 6DoF position).
3. It is intersected with a plane at the chosen distance and width; the height follows the source aspect ratio.
4. The hit point is a texture coordinate on the virtual screen, and the depth-based stereo warp is applied on top. Outside the screen is black (transparent on optical see-through glasses).

**Defaults:** 2 m distance, 1.4 m width, 46° diagonal FOV, 63 mm IPD.

**Tested on the dev PC** with a fixed simulated pose:
* yaw 0° gives a centred screen in both eyes;
* yaw 20° (head turned left) moves the screen right in view with correct perspective.

## Hand tracking with glasses
Glasses have no hand camera. Use a **webcam** (Camera page → webcam → Camera hand model); the hand pointer, gestures and air writing work the same.

## Still to do
* Hardware tests: XREAL HID (IMU stream, display-mode switch), and the EDID names of each brand.
* Read XREAL's calibration JSON (biases); add magnetometer yaw correction.
* Native SDK integrations for VITURE / RayNeo / Rokid (only if licences allow).
* Webcam face tracking inside OdySee (would need a face-landmark model download); for now use OpenTrack.
