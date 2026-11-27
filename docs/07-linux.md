# Linux support: feasibility and plan

## What 3D on Linux needs

| Layer | Windows today | Linux status |
|---|---|---|
| Video signal 3840×2160 @ ≤165 Hz over DP/HDMI | GPU driver | ✅ works like any 4K monitor |
| DDC/CI (brightness, input, picture mode …) | dxva2 | ✅ `ddcutil` / `/dev/i2c-*`. Same VCP codes (docs/re/04) |
| **Panel 3D flag** (lenticular lens switch) | `mtkDeviceProxy` + `CLIBMTKUSB` → vendor SCSI `E9 61` | 🟡 **feasible**: the monitor's MTK USB function takes vendor SCSI CDBs. On Linux they go through `SG_IO` on `/dev/sgN` (or libusb BOT) |
| Monitor status / notifications | vendor SCSI `E9 60` polled every ~65 ms | 🟡 same as above; just a poll loop |
| **Eye tracking** (stereo camera in the bezel) | SRService (Leia, closed source) | 🔴 closed. Samsung tells users to enable the "stereo camera" device, so it may enumerate as a UVC device, but the tracking algorithms are proprietary |
| **Weaving** (sub-pixel interlacing for the lens) | Leia SR weaver (DX11/12/GL/Vulkan) | 🔴 closed. It needs per-panel calibration (slant, pitch, view count: `getSlant/getPx/getN/getDoN` in SRCore) that lives in the runtime |

**Result:** a Linux "driver" can deliver monitor control (DDC + 3D flag + status) soon. Full glasses-free 3D needs either (a) Leia shipping a Linux runtime (their new Apache-2.0 C SDK repo `LeiaInc/LeiaSR-Runtime` is empty for now), or (b) an open re-implementation of eye tracking and weaving. Option (b) is a research project, but the weaver maths is well known for slanted lenticulars. The missing piece is the panel calibration, which could be read out on Windows from the SR runtime once and stored per device.

## Step 1: confirm the USB function (needs the monitor on a Linux box)

```bash
lsusb -v | less                      # find the MediaTek / Samsung device inside the monitor's USB hub
ls /sys/bus/usb/devices/*/bInterfaceClass   # 08 = mass storage → sg device, ff = vendor → libusb
dmesg | grep -i -E 'usb-storage|sg|scsi'
lsscsi -g                            # map to /dev/sgN
```

## Step 2: the 3D flag via sg3_utils (no code)

```bash
# status (E9 60), 512 bytes in. Byte 3 = 3D state
sudo sg_raw -r 512 /dev/sgN e9 60 00 00 00 00 00 00 02 00 00 00 00 00 00 00

# 3D on (E9 61), 512 bytes out: [01 00 00 00 d2 00 …]
printf '\x01\x00\x00\x00\xd2' > on.bin; truncate -s 512 on.bin
sudo sg_raw -s 512 -i on.bin /dev/sgN e9 61 00 00 00 00 00 00 02 00 00 00 00 00 00 00
```
⚠️ Double-check `/dev/sgN` is the monitor, not a disk. 0xE9 is a vendor opcode.

## Step 3: odysee for Linux

Planned layout (portable parts of `OdySee.Core` are already OS-independent: `Framing`, `MtkCommands`, `MtkStatus`, `Capabilities`):

```
odysee-linux/
  udev/70-odyssey3d.rules     # give the 'video' group access to the monitor's sg node by VID:PID
  src/MtkSgDevice.cs          # SG_IO ioctl implementation of the E9 60/61 calls (replaces MtkScsiDevice)
  src/DdcLinux.cs             # /dev/i2c-N, address 0x37, MCCS framing (or shell out to ddcutil)
  odysee-daemon               # polls E9 60, exposes D-Bus org.odysee.Monitor1 { ThreeD, Pip, Pivot, Source3D }
```
No kernel driver is needed. Everything runs in userspace through existing kernel interfaces (`sg`, `i2c-dev`). If the function turns out to be vendor-class rather than mass storage, replace `sg` with libusb Bulk-Only-Transport framing (31-byte CBW with the same CDB).

## Step 4 (long term): open weaving
1. Dump the panel calibration on Windows through the SR SDK (`SRCore` getters: physical size, resolution, dot pitch, **slant**, `px`, `n`, `d/n`) into a JSON file per monitor.
2. Write a Vulkan/GL post-process that interlaces N views for the slanted lenticular (StereoLoom and DisplayXR are references for the API side).
3. Eye tracking: start with a fixed sweet-spot (no tracking, like the "2-view at optimal distance 70 cm" guide in the Hub), then add tracking with an open face-landmark model on the stereo camera if it enumerates as UVC.
