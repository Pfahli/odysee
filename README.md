# OdySee Hub <sup>Beta</sup>

**Your games, films and videos in glasses-free 3D on the Samsung Odyssey 3D.**

OdySee Hub is a free, open companion to Samsung's Odyssey 3D Hub. It puts everything you want to see in 3D into one library made
for the 3D screen, finds the best way to show each game and video in 3D, and sets it up for you.

![OdySee Hub](docs/images/0.5.1/home.jpg)

**[Download the latest release](https://github.com/Pfahli/odysee/releases/latest)**: unpack the ZIP anywhere and start
`OdySeeHub.exe`. Windows 10/11 x64, no installation, no .NET needed. OdySee updates itself with one click.
What's new: [changelog](CHANGELOG.md).

> Not affiliated with Samsung, Leia or Acer. OdySee works together with Samsung's free Odyssey 3D Hub (see
> [Before you start](#before-you-start-install-samsungs-odyssey-3d-hub)).

## Features

### A 3D-optimized interface
The library is designed for the glasses-free 3D panel. Switch 3D on (**D**) and the whole interface is woven for the Odyssey:
the selected cover and its title logo float in front of the others, backgrounds have depth, and the pointer follows the depth of
what is under it. Home, Movies and Games are tabs at the top; the window and full screen look the same. 3D depth and
convergence of the library are two sliders in its settings.

![Library settings: layout, 3D depth and convergence, navigation sounds](docs/images/0.5.1/library-settings.jpg)

### Box art for everything
Covers, title logos and full-size backgrounds come from Steam and The Movie Database (TMDB). Don't like one? Pick another cover,
logo or background per title. Five layouts (rows, tiles, cross bar, coverflow, showcase), switched with **S**. Under each game's
title: its short description from Steam and one plain sentence on how OdySee brings it into 3D.

![Games: the game's description and how it comes into 3D](docs/images/0.5.1/games.jpg)

### Automatic 3D optimization for games
OdySee finds your games (Steam, Epic, GOG, Xbox app and games you add yourself) and chooses the best way to show each one in 3D,
real 3D first, AI last:

* **Native**: games Samsung supports in its own hub, and games with their own 3D (OpenCiM).
* **In-game 3D layers**, woven inside the game: **wiz3D** first for the 400+ games it lists as working, then Geo-11 (DirectX 9/11,
  Unity, Unreal 4), OGL3D (OpenGL), VK3D (Vulkan) and DX12_3D (DirectX 12).
* **2D → 3D** with a depth AI for everything else.

The "3D enabled Games" row shows what works, with each game's method on the info line. Layers are placed in the game folder only
while you play and removed afterwards (crash-safe), and online games with anti-cheat never get one. The monitor switches to 3D
by itself when a game starts and back when it ends.

**In-game 3D panel (Ctrl+Alt+O)** in every 3D game: depth, convergence and 3D on/off live for wiz3D, Geo-11 and the
OGL3D / VK3D / DX12_3D wrappers (wiz3D also has presets and swap eyes). It shows over the game without minimising it. In games with their own 3D it says
where the game's 3D options are.

**Setup guides** for games that need a few manual steps (GTA V, Minecraft: Java Edition, OpenCiM): each step shows ✓ when it is
done or what is still missing, with buttons for what OdySee can do itself (downloads, the Minecraft launcher profile, starting the
game). The guides are in [docs/guides](docs/guides).

**Tested in 3D** (more in [game compatibility](docs/15-game-compatibility.md)):

| Game | How |
|---|---|
| GTA V (Story Mode) | wiz3D with OdySee's Social Club fix (setup guide) |
| Minecraft: Java Edition | StereoCraft mod in its own launcher profile (setup guide) |
| Planet Coaster, Planet Zoo, Cities: Skylines | Geo-11 |
| Transport Fever 3 | VK3D |
| Cities in Motion | OGL3D |
| OpenCiM | its own built-in 3D |

Not working yet: RollerCoaster Tycoon 3, City Bus Manager.

### Films, shows and videos in 3D
Point OdySee at your movie folders. It recognises side-by-side and top-and-bottom 3D (from the name or from the picture), finds
posters and details on TMDB and sorts everything into Native 3D, Movies, Shows and Videos. A click opens a title's page with the
rating, the 3D format, seasons and episodes. OdySee remembers where you stopped, and the tiles show how much you watched. The
selected title plays silently in the background.

![Movies](docs/images/0.5.0/movies.jpg)

### 3D Player for any video
Paste a link from YouTube, Vimeo and many other sites, or open any file, and it plays in 3D: real 3D videos as they are, 2D
videos converted to 3D on the fly. **Add to library** keeps a link for later.

![3D Player](docs/images/0.5.0/player.jpg)

### Controller support
Play from the couch: an Xbox controller works everywhere (A play, B back, triggers switch tabs, View toggles 3D, Start opens the
settings). The on-screen hints show controller or keyboard buttons, whichever you used last.

### And more
* Monitor controls: 3D on/off with a hotkey, brightness and picture modes from Windows (DDC/CI), tray icon.
* Eye tracking and weaving settings Samsung's hub does not show.
* AR glasses and hand tracking (experimental).
* All settings in one panel, also in full screen.
* In English and German (follows the Windows language).

![Settings](docs/images/0.5.0/settings.jpg)

**Beta:** OdySee is young and changes quickly. Please report what does not work: the bug button next to the settings gear sends
a report with a screenshot and the anonymised log (no GitHub account needed), or open an
[issue](https://github.com/Pfahli/odysee/issues).

## Before you start: install Samsung's Odyssey 3D Hub

OdySee works **together with** Samsung's free **Odyssey 3D Hub**; it does not replace the parts only Samsung can ship. The Hub installs:

* the USB link to the monitor (`mtkDeviceProxy`), which switches 3D on and off;
* the **LeiaSR runtime**, used for eye tracking and glasses-free 3D weaving (`C:\Program Files\LeiaSR\Platform\bin`);
* the driver for the tracking camera.

Without it, OdySee cannot use the 3D screen. Also connect the monitor's **USB upstream cable** to the PC: eye tracking runs over it.

**Where to get it:**

* **Microsoft Store:** search for *Odyssey 3D Hub*.
* **Samsung:** go to the [support page](https://www.samsung.com/support/) and search for your monitor (G90XF), then download the software.

Restart the PC after installing.

If the Hub is missing, the OdySee Hub home page shows the same notice with both links.

**Samsung's auto detection:** OdySee switches off Samsung's own full-screen auto detection, *Auto convert* and the *Split (SBS)* video type. Those options pushed YouTube, games and OdySee's own windows into Samsung's converter.

* OdySee writes these settings to Samsung's settings file at every start. A backup is kept as `SettingsInfo.json.odysee-bak`.
* A running Samsung Hub only reads that file when it starts. *Settings → Official Hub → Apply now* restarts it; Windows asks for administrator rights.
* Untick *Let OdySee manage Samsung's 3D Hub* on the same page to keep Samsung's own settings.

# How it works (for developers)

OdySee started as a reverse-engineering project: it documents how the official **Odyssey 3D Hub 1.6.1** talks to the monitor and ships an independent library, CLI and hub built on those findings. Vendor binaries are analysed locally for interoperability and are **not** redistributed.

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
| [src/OdySee.SelfTest](src/OdySee.SelfTest) | hardware-free checks (incl. a software monitor emulator) |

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

## Earlier versions (OdySee Hub 0.2, 0.3)

Feature list: [docs/09-driver-features.md](docs/09-driver-features.md). Mockups: [docs/design/mockups](docs/design/mockups) (also published as a private design canvas). Screenshots of the real app: [docs/design/screenshots](docs/design/screenshots).

![Dashboard](docs/design/screenshots/01-dashboard.png)

### v0.3: tray, brightness, picture modes
Tray icon with a quick flyout, Windows-integrated brightness (DDC/CI + Windows WMI, hotkeys, OSD) and icon tiles for picture mode.

<img src="docs/design/screenshots/07-tray-flyout.png" width="320"> <img src="docs/design/screenshots/08-brightness-osd.png" width="420">

## License
OdySee is free software under the [GNU General Public License v3.0](LICENSE). Third-party components keep their own licences (see `THIRD-PARTY-NOTICES.txt` in the release). The LeiaSR runtime and Samsung's software are not part of this project and are not covered by this licence.
