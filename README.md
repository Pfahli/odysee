# Ody-See: open tooling for the Samsung Odyssey 3D

An unofficial reverse-engineering and tooling project for the **Samsung Odyssey 3D** (G90XF, 27" 4K glasses-free 3D, Leia SR eye-tracked lenticular). It documents how the official **Odyssey 3D Hub 1.6.1** talks to the monitor and ships an independent library, CLI and replacement hub that use those findings.

> Not affiliated with Samsung, Leia or Acer. Vendor binaries are analysed locally for interoperability and are **not** redistributed (`extracted/` and `downloads/` are git-ignored).

## Before you start: install Samsung's Odyssey 3D Hub

OdySee works **together with** Samsung's free **Odyssey 3D Hub**; it does not replace the parts only Samsung can ship. The Hub installs:

* the USB link to the monitor (`mtkDeviceProxy`), which switches 3D on and off;
* the **LeiaSR runtime**, used for eye tracking and glasses-free 3D weaving (`C:\Program Files\LeiaSR\Platform\bin`);
* the driver for the tracking camera.

Without it, OdySee cannot use the 3D screen.

**Where to get it:**

* **Microsoft Store:** search for *Odyssey 3D Hub*.
* **Samsung:** go to the [support page](https://www.samsung.com/support/) and search for your monitor (G90XF), then download the software.

Restart the PC after installing.

If the Hub is missing, the OdySee Hub home page shows the same notice with both links.

**Samsung's auto detection:** OdySee switches off Samsung's own full-screen auto detection, *Auto convert* and the *Split (SBS)* video type. Those options pushed YouTube, games and OdySee's own windows into Samsung's converter.

* OdySee writes these settings to Samsung's settings file at every start. A backup is kept as `SettingsInfo.json.odysee-bak`.
* A running Samsung Hub only reads that file when it starts. *Settings → Official Hub → Apply now* restarts it; Windows asks for administrator rights.
* Untick *Let OdySee manage Samsung's 3D Hub* on the same page to keep Samsung's own settings.

## What we found (short)

```
Hub (C#) ──P/Invoke──▶ txBridge.dll ──shared-memory bus "RHub2LFD"──▶ mtkDeviceProxy.exe (x86) ──CLIBMTKUSB──▶ USB vendor SCSI ──▶ MediaTek scaler
   │                                    [BEGIN(id):LEN(n)] PC2MON:CMD:Set3dFlag 1 [END(id)]      E9 61 … data[0]=flag      (firmware M-F9027GCZA)
   └─P/Invoke──▶ LeiaSR SimulatedRealityCore/Displays (lens hint, eye tracking, weaving)
   └─named pipe \\.\pipe\Odyssey3DHubPipe ◀── Unity UI (OH/<cmd>/<sub>/<payload>)
```
* The panel's 3D (lens) mode is **one vendor SCSI command**. Status (PIP, pivot, 3D-capable input, 3D, FW pending) is another (`E9 60`).
* The bus protocol is plain text and was **validated live against Samsung's own proxy**.
* The firmware exposes full **DDC/CI** (brightness, input, picture mode …) plus MStar debug commands.
* Most tuning the Hub *could* do (crosstalk, ACT, latency) is never exposed. The values exist only in the SR SDK.

## Repository map

| Path | Content |
|---|---|
| [docs/08-hub-architecture.md](docs/08-hub-architecture.md) | **OdySee Hub architecture**: displays, game library, open profiles, pipelines, journal |
| [profiles/](profiles/) | open game profile database (schema in its README) |
| [src/OdySee.Games](src/OdySee.Games) | game library scanners, profiles, Geo-11/ReShade/Samsung pipelines, sessions |
| [docs/05-features-and-settings.md](docs/05-features-and-settings.md) | **One-page reference of every feature and setting, visible and hidden** |
| [docs/06-developer-guide.md](docs/06-developer-guide.md) | How game/app developers use OdySee (C#, Unity, C/C++/Unreal) |
| [docs/07-linux.md](docs/07-linux.md) | Linux feasibility: what works in userspace (DDC, 3D flag), what's closed (tracking, weaving) |
| [docs/research/01-ecosystem-and-references.md](docs/research/01-ecosystem-and-references.md) | LeiaSR SDK, StereoLoom, NewAxis, Rendepth …, licences, user complaints |
| [src/OdySee.Core](src/OdySee.Core) | Library (C# 9, no dependencies): `Bus`, `Proxy`, `Usb`, `Ddc`, `Sr`, `Hub`, `Diagnostics`, `Emulation` |
| [src/OdySee.Cli](src/OdySee.Cli) | `odysee` command-line tool |
| [src/OdySee.Hub](src/OdySee.Hub) | **OdySee Hub**: WPF replacement/companion hub |
| [src/OdySee.SelfTest](src/OdySee.SelfTest) | 26 hardware-free checks (incl. a software monitor emulator) |

## Build

Requires the .NET 10 SDK (no NuGet packages needed).
```powershell
cd src
dotnet build OdySee.sln -c Release
dotnet run --project OdySee.SelfTest
.\OdySee.Cli\bin\Release\net10.0\odysee.exe probe
.\OdySee.Hub\bin\Release\net10.0-windows\OdySeeHub.exe
```
The official Odyssey 3D Hub must be installed: OdySee uses its `mtkDeviceProxy.exe` for USB access (32-bit vendor DLL).

## OdySee Hub features (beyond the official Hub)
* Live monitor status: USB link, 3D-capable input, PIP, pivot, FW pending, 3D state
* 3D on/off with confirmation, global hotkey, optional **watchdog keep-alive**
* **Auto-3D per application** (foreground process rules)
* Choice between the raw 3D flag and the cooperative **SR lens hint**
* **DDC/CI picture controls**: brightness, contrast, RGB gains, input, picture mode, colour preset, power
* Raw bus console and live proxy log (bus + UDP debug mirror)
* Raw editor for the official Hub's `SettingsInfo.json`, with push to the official service

## Status
Static RE is complete for the device path. The library is validated against the real proxy **without** a monitor attached. Some checks need the monitor connected over USB.

## Driver app (OdySee Hub 0.2)

Feature list: [docs/09-driver-features.md](docs/09-driver-features.md). Mockups: [docs/design/mockups](docs/design/mockups) (also published as a private design canvas). Screenshots of the real app: [docs/design/screenshots](docs/design/screenshots).

![Dashboard](docs/design/screenshots/01-dashboard.png)

### v0.3: tray, brightness, picture modes
Tray icon with a quick flyout, Windows-integrated brightness (DDC/CI + Windows WMI, hotkeys, OSD) and icon tiles for picture mode.

<img src="docs/design/screenshots/07-tray-flyout.png" width="320"> <img src="docs/design/screenshots/08-brightness-osd.png" width="420">

## License
OdySee is free software under the [GNU General Public License v3.0](LICENSE). Third-party components keep their own licences (see `THIRD-PARTY-NOTICES.txt` in the release). The LeiaSR runtime and Samsung's software are not part of this project and are not covered by this licence.
