# Changelog

## 0.5.3 — new settings, 3D panel for the library, full side-by-side films

![Settings: the list on the left, each page as one card](docs/images/0.5.3/settings-devices.png)

### Settings, rebuilt
- **Eight clear sections instead of fourteen**: General, 3D Display, Movie library, Game library, 3D Conversion, Devices, Online services, Advanced. Tools, Picture, Automation, Depth models and Eye tracking are gone as separate entries; their settings moved where you would look for them.
- **Written for the 3D view**: the settings list stays on the left, each page is one card in the look of the in-game panel (Ctrl+Alt+O). Every row has an icon, its name and the current value; switches and sliders sit in the row, details open on a sub-page (›), and a line at the bottom says what the chosen row does. The gear at the top opens the settings directly.
- **Devices**: the Samsung Odyssey 3D with its state (monitor, USB cable for eye tracking, 3D, Samsung's 3D software), Samsung's 3D Hub, eye-tracker fine-tuning, XR glasses with head sensors and virtual screen, and monitor controls, on one page.
- **Online services**: all API keys in one place (TMDB, OpenSubtitles, SteamGridDB) with *Paste key*, which works in the 3D view too.
- **Game library settings**: scan, add a game by hand, import the Samsung list, the question after a game, and the 3D tools (wiz3D, 3D layers, ReShade).
- **Animations**: the settings slide in, pages change with their rows rising into place, buttons, pills and switches fade on hover and focus.
- **Neutral background**: no title art or background video behind the settings any more.
- **Mouse**: the focus no longer jumps with the pointer, the wheel scrolls freely, sliders can be dragged.
- **"2D → 3D" is now called "3D Conversion"** everywhere.
- **No technical words**: "weaving" is gone from the texts.

![Settings: 3D Conversion](docs/images/0.5.3/settings-3d-conversion.png)

### 3D panel (Ctrl+Alt+O)
- **For the 3D library too**: depth and convergence of the library are no longer in the settings; Ctrl+Alt+O, a right click on the 3D switch, or **View + Menu on a controller** open the panel with 3D on/off, depth and convergence.
- **Controller chord everywhere**: holding View + Menu opens the panel in games as well, like Ctrl+Alt+O.

### 3D player
- **Full side-by-side films** (e.g. 3840×804 marked 2.39:1): one eye was black. Windows' decoder reports the shown size only a moment after the file opens; the player now takes it and keeps the full resolution per eye.
- **Right click on the 3D icon** chooses the 3D mode: detect, side by side, top / bottom, 2D video with the depth AI, or 2D.
- **3D format from inside the film**: the player looks at pictures a fifth, a third and half way in instead of the first seconds (black, logos, titles); the library checks a picture 20 % in.
- **Player page in the new design** in the 3D view: play a link from the clipboard, open a video, recently played, depth AI, subtitles, repeat.
- **Samsung's depth models in the player's AI list** (when Samsung's Odyssey 3D Hub and its key are on the PC).

### Library and games
- **Film pages like a TV app**: a film opens its own page with backdrop, logo, details, episodes and subtitles; after a film the 3D view comes back.
- **Pictures for games that are not on Steam**: with a free SteamGridDB key, Minecraft, Battle.net, EA and hand-added games get covers, backgrounds and logos; the artwork picker lists SteamGridDB's pictures after Steam's.
- **Tags with icons**: store icons, a SteamDB rating meter, and tags stay readable in small windows; title logos keep their distance from the tags.
- **OdySee Hub mark** at the top left, tabs renamed Home, Movies, Games.
- **Background videos stop** while the settings or the menu are open; changing the library layout applies at once.
- **Game won't start again after closing**: a click on Play while OdySee still waited for a launcher to restart the game did nothing; it now ends that wait and starts the game (or brings a running game to the front).
- **GTA V with wiz3D**: frameless window at screen size; Ctrl+Alt+O takes input.
- **Minecraft**: Sodium 0.9.3 and later break the StereoCraft mod (the game crashed when a world loaded); OdySee now downloads the Sodium version that matches and the setup guide warns about a mismatched one.

### Other
- **Bug reports without a GitHub account**: reports, crash reports and ratings go to GitHub through OdySee's report relay.
- **German translation checked** throughout (about 300 new or corrected texts).

## 0.5.2 — setup guides, Planet Zoo, the 3D panel everywhere

- **Setup guides with checks**: games that need manual steps (GTA V, Minecraft: Java Edition, OpenCiM) have a "Setup guide" tile on their page in the 3D library. Each step shows ✓ when OdySee sees it done, or what is still missing, with buttons for what OdySee can do itself (download wiz3D or the GTA V fix, download StereoCraft and Sodium for your Minecraft version, create the "OdySee 3D" launcher profile, start the game). Games with an open step say "Needs setup" in their description. The guides are Markdown files in the repository (docs/guides) and newer versions are fetched at start, so they can improve without a release.
- **GTA V fix as its own download**: OdySee's wiz3D build with the Social Club overlay fix (wiz3D commit 578b571 plus a small patch, LGPL-2.1, source and patch inside the ZIP) is a separate download from this release, used for GTA V only. The normal wiz3D stays the stock build and keeps updating itself.
- **Planet Zoo in 3D**: Planet Zoo ends at once with any dxgi.dll next to it, so OdySee's layer is loaded into the running game instead. Geo-11 refuses the newer swap-chain interface the game asks for (it showed a white window forever), so OdySee's layer answers it for Geo-11, and it now weaves on the real swap chain behind Geo-11's, after Geo-11 has drawn both eyes.
- **Ctrl+Alt+O in every 3D game**: the panel no longer takes the focus over a full-screen game (Planet Zoo and RollerCoaster Tycoon 3 minimised when it opened). Planet Zoo and Planet Coaster run borderless for the 3D session (put back afterwards), so the panel can show over them. In GTA V, which blocks Windows hotkeys while it has the focus, the key now also arrives through a keyboard hook that runs only during a game session.
- **Panel for VK3D, OGL3D and DX12_3D games** (Transport Fever 3, Cities in Motion): depth and convergence −/+, auto convergence, 3D on/off and "show values", sent to the wrapper's own keys. Before, the panel said "Not in 3D".
- **Panel for Geo-11 in 32-bit games** (woven by SRWeave): depth and convergence sliders instead of the 2D → 3D offer.
- **Games with their own 3D** (OpenCiM): Ctrl+Alt+O says where the game's 3D options are (Settings > Graphics > Stereo 3D), also when you start the game yourself.
- **Old games and display scaling**: 32-bit games that do not know display scaling (RollerCoaster Tycoon 3) are started as DPI-aware for the session, so Windows no longer puts their picture into a corner at 125–200 %.
- **Icons on Windows 10**: the 3D library drew its icons with a Windows 11 font only; on Windows 10 they were empty squares. It now falls back to Windows 10's icon font (and Segoe UI for text).
- **3D library in the window on a second monitor**: on a monitor whose scaling differs from the main one, the picture covered only part of the window (black and white edges). The view now measures the window the way the Hub does.
- **Film library opens faster**: the black bars of each film were measured again on every start (a Windows thumbnail per file, about a minute for 1000 films); they are now kept between starts.
- **No whole drive as a film folder**: the first-start setup no longer suggests the Windows Videos folder when it is the root of a drive.
- **Pages in the window**: rows no longer slide under the page title when scrolling (Tools, setup guides).
- **Game logs**: the session log notes the game's exit code and how long it ran, which tells a crash from a launcher handing over.

## 0.5.1 — games in true 3D

![Games: wiz3D first, the game's description and how it comes into 3D](docs/images/0.5.1/games.jpg)

- **Minecraft: Java Edition in true stereo**: with the StereoCraft mod (Fabric, LGPL-3.0, needs Sodium) in its own launcher profile "OdySee 3D" (own game folder, your saves linked, your normal Minecraft untouched), Minecraft draws a picture for each eye side by side and OdySee weaves it for the Odyssey as soon as the game window is up. The Games page offers it as "StereoCraft" once the profile is set up.
- **OpenCiM in the game library**: the open-source Cities in Motion engine shows up when it is installed. It has Leia SR built in, so OdySee only starts it ("Built-in 3D"; Stereo 3D in OpenCiM's graphics settings) and puts nothing in its folder.
- **GTA V with wiz3D: the Social Club overlay**: the overlay creates its own Direct3D 11 device in the game, and wiz3D wrapped it too, which crashed the game. A small wiz3D change (a per-game list of overlay modules whose devices stay unwrapped, to be offered to the wiz3D project) fixes it; with it, Story Mode runs in 3D. Until wiz3D ships it, GTA V can still crash with the stock wiz3D build.
- **Steam games with start arguments** are started with steam.exe -applaunch, so Steam no longer shows its "start with these arguments?" dialog (that dialog also blocked every later start).
- **Game descriptions in the 3D library**: under the title the game's short description from Steam (in your language), then one plain sentence on how OdySee brings it into 3D.
- **New type in the 3D library**: Outfit for titles and labels, Manrope for text (both SIL Open Font License, bundled); calmer tags without capitals and outlines.
- **Hand pointer** over games, buttons and other clickable things in the 3D library.
- **No borrowed backdrop**: a game without artwork (Minecraft) shows the plain background instead of the previous game's picture.
- **Ctrl+Alt+O works in GTA V with wiz3D**: the panel finds the game through a lighter process query (GTA V blocks the one used before); if the hotkey is taken at start (e.g. by the previous OdySee instance still closing), it is registered again a few seconds later.
- **Tray: left click opens the Hub**, the right-click menu has everything (3D, SBS / 2D → 3D for the active window, brightness, picture mode, Hub, quit) and shows "connected" whenever an Odyssey 3D is attached.
- **Picture mode only where the monitor takes it**: the Odyssey 3D's current firmware no longer offers picture mode over DDC/CI (VCP 0xDC is gone from its capability list, writes were silently ignored); OdySee now checks the list and otherwise says to set it in the monitor's menu.
- **wiz3D updates on its own**: independent of OdySee's version, at start (at most every 12 hours) the newest wiz3D build and its compatibility list are fetched; "Keep wiz3D up to date automatically" in Tools turns it off.
- **New tray menu**: right-clicking the tray icon opens a menu in the in-game panel's look: 3D on/off, 2D → 3D or SBS mode for the active window (and stop), brightness slider, open the Hub, in-game settings, quit.
- **3D library: shortcuts behind an info button**: the key hints (Browse, Sections, Play …) are folded behind a round info button next to the 3D switch; a click or F1 shows them.
- **3D library: info line as tags**: layer, rating and store appear as separate pills under the title.
- **Smoother frosted glass** behind the controls (no more stripes over sharp edges).
- **wiz3D sliders in the in-game panel (Ctrl+Alt+O)**: in a wiz3D game the panel shows depth, convergence and a fine trim as sliders, wiz3D's three presets (gentle / normal / strong), 3D on/off and swap eyes. The values go into wiz3D's own UserProfile.xml (other entries stay) and wiz3D reloads them the way it picks up edits of that file (its Ctrl+F5, sent briefly to the game); they are kept for the game. The numpad keys still work.
- **wiz3D as the first 3D layer**: the Stereopticon project's universal stereo wrapper (stereopticon.org, LGPL-2.1, based on iZ3D) renders both eyes in the game and weaves for the Odyssey itself. OdySee uses it first for every game wiz3D lists as working (its compatibility list of 400+ games, and its profiles by exe), before Geo-11: the right build folder (API, 32/64-bit) goes next to the game for the session, the config is set to SR weaving without statistics, and the game's notes are applied (GTA V: -nobattleye, its Stereo 3D option, DirectX 11, TXAA off). Other wiz3D render paths (DX9, DX10/11, Vulkan, HD3D, 3D Vision Direct, OpenGL) can be picked per game. Tools has Download wiz3D / Check for update (newest nightly, compatibility list refreshed each time).
- **GTA V no longer hangs on "Initialisierung" in 3D**: Rockstar's new overlay (since November 2026, -scEnableOverlayV3, drawn with Direct3D 12) cannot hook beside geo-11 and the game waits for it forever. For 3D sessions OdySee removes that switch before Social Club reads it, so the older Direct3D 11 overlay is used.
- **GTA V in 3D with the community recipe for SR displays**: with 3DJ's GTA V fix and Acer's SpatialLabs geo-11 build downloaded (Tools), OdySee installs exactly the setup that works on Leia / SR displays (MTBS3D, November 2026): the fix's INIs and shader fixes, the SpatialLabs geo-11 that weaves for the display itself, the 3DMigoto Loader, and for the session DirectX 11, Stereo 3D on, TXAA off, exclusive full screen, Post-FX High, no depth of field. Started through Steam with -nobattleye, Story Mode only.
- **GTA V 3D setup following the geo-11 HowTo**: for a 3D session GTA V's own stereo option is switched on and the game runs in exclusive full screen (put back afterwards). While Geo-11 is loaded into the game, no Direct3D 12 device can be created in it (the game is Direct3D 11), so an overlay can no longer make Geo-11 end the game.
- **GTA V no longer closes after the loading screen in 3D**: Geo-11 in hook mode ended the game when an overlay created a Direct3D 12 swap chain; OdySee's weaver, which sits in front of it, now turns those down while Geo-11 is loaded into the game. Beside Geo-11 in hook mode the weaver works without its own graphics context state. The weaver guards each step of a woven frame, always puts the game's graphics state back and names the failing step in its log.
- **No more "An install is already active"**: the 3DMigoto Loader is ended before the game folder is put back (it kept its file locked), the restore retries for a few seconds when a file is still in use, and an earlier session of the same game that was not put back is restored before the next start.
- **Geo-11 for games that ignore DLLs next to them (GTA V)**: GTA V loads Direct3D only from Windows, so Geo-11 in its folder was never used. Now Geo-11 is loaded into the game through the 3DMigoto Loader (hook mode), and OdySee's weaver is loaded into the game process as soon as it starts. Single-player only (GTA V runs without BattlEye then).
- **Depth and convergence of the 3D library**: two sliders in the library settings (also in the 3D view's settings, with the controller): 3D depth 0–200 % (how strongly covers, titles and menu stand out) and convergence −10 … +10 (where the screen plane sits). They act at once in open 3D views and are saved.
- **Type your own convergence**: in the in-game 3D panel the convergence number can be clicked and typed in (Enter applies, Esc goes back), and the slider goes up to 80 instead of 10 (fine steps at the low values). Geo-11 takes values up to 81.91.
- **GTA V really without BattlEye**: OdySee starts it through PlayGTAV.exe with -nobattleye (also in the launcher's args.txt for the session), so the Rockstar Games Launcher starts the game instead of the BattlEye launcher. Steam starts it with -nobattleye (like Steam's launch options), so the game counts as the Steam purchase and does not ask for activation; Steam may ask once whether to start it with that argument.
- **GTA V at the Odyssey's resolution**: before a 3D start OdySee writes the Odyssey's current mode (e.g. 3840 × 2160, 165 Hz) and its output into GTA V's settings.xml, so Simulated Reality no longer complains about a wrong display resolution (a resolution from an earlier monitor stayed there). Only differing values are changed; the original file is kept once as settings.xml.before-odysee.
- **Crash recovery waits for a running game**: if the Hub was closed or restarted during a 3D session, it no longer restores the game folder while the game still runs (that took away the 3D panel's files under the running game). It restores the folder once the game has quit.
- **No green overlay in Geo-11 games**: OdySee turns off 3DMigoto's shader hunting (hunting = 0 in d3dx.ini) for every Geo-11 session; the generic DirectX 11 package had it on, which showed green text over Guild Wars 2.
- **Game start card**: after clicking Play, a card at the bottom right shows the game's cover and title, what is happening (3D layer, monitor, launcher, game) and the time so far, until the game runs (games like GTA V take about 20 s until their launcher appears). Errors stay on the card.
- **No 3D layer under BattlEye and similar anti-cheat**: these block DLLs in the game folder, so the game would not start (GTA V: "D3D9.dll blocked", then 0xc000009a). Such games now get the 2D → 3D converter; Geo-11 and ReShade refuse with the reason. BattlEye is also recognised by a *_BE.exe next to the game.
- **GTA V in 3D: Story Mode only**: OdySee starts GTA V without BattlEye for its 3D sessions (as the Rockstar Games Launcher's "BattlEye off" for Story Mode: -nobattleye at the start and in commandline.txt, put back after the session), so Geo-11 can load. The Games page, the 3D library and the start card say "Story Mode only"; GTA Online needs BattlEye, so start the game normally for it.
- **GTA V and other DirectX 11 games no longer counted as DirectX 9**: an import of d3d9.dll (often only for debug markers) no longer wins over the DirectX 11 the game loads.
- **Softer title shadow** in the 3D library: blurred instead of a hard dark copy.
- **USB cable warning only when it matters**: no banner and no tray message any more (the cable also drops while the monitor is in standby). Switching to 3D without the cable opens a dedicated warning that waits for the cable and goes on by itself once it is plugged in (or "Continue anyway" / "Cancel"): for games, the 3D library, the player, 2D → 3D, the 3D button and hotkey, the tray and the library's 3D switch.
- **Navigation sounds**: with a controller or the keyboard the library answers with short sounds: a light tick for moving (D-pad, arrows), a soft knock at the end of a row, rising notes for select, falling notes for back, a whoosh for switching sections, a chord for the menu, a sparkle for 3D on/off. Made by OdySee itself (no sound files). "Navigation sounds" in the movie library settings turns them off.
- **Reports without a GitHub account**: bug reports, crash reports and shared ratings go to the OdySee report relay, which files them as GitHub issues; the screenshot and the log are attached as files. Without the relay the browser way stays.
- **Setup in the background**: "Continue in the background" closes the setup window while the libraries are set up; a small glass pill at the bottom right of the library shows the progress and the time left, then the rows refresh.
- **Frosted glass behind the window buttons** (report a bug, settings, full screen, minimise, maximise, close), so they read on any picture.
- **Setup progress**: while the setup scans your movie folders it shows a progress bar with percent, what it is doing (looking titles up on TMDB, downloading posters and backgrounds), the title it is on, how many of how many, and the time left.
- **How was it in 3D?** After a 3D game session OdySee asks for a rating (stars, quick tags like "looked flat" or "flicker", a comment). Ratings are kept on this PC; "Report to developers" opens a prefilled report on GitHub, also when a game ran great. A game rated 5 stars is never asked about again.
- **Crash reports**: when a game crashes in 3D (Windows Error Reporting, a Windows error exit code, or it did not start), OdySee asks what happened and shows the automatic report: game, 3D layer, crash cause, versions, GPU and the session log, without user names or personal paths. "Report on GitHub" opens it as a new issue in the browser, where you check and send it with your own account.
- Off with "Ask how 3D worked after a game" on the Games page.
- **Report a bug**: the bug button beside the settings gear opens a report with common issues to pick, a description, a screenshot of the OdySee window (or a picture you choose) and the OdySee log, anonymised (user name, PC name, personal folders, e-mail addresses, keys, links and video file names taken out; shown before sending). GitHub opens with the text filled in, the screenshot is on the clipboard (Ctrl+V) and a folder with the screenshot and the full log opens to drag them in.

![Home with the new type and tags](docs/images/0.5.1/home.jpg)

![Library settings: layout, 3D depth and convergence, navigation sounds](docs/images/0.5.1/library-settings.jpg)

## 0.5.0 — the 3D library

OdySee now opens on a library for your films, shows, videos and games, in the same look in the window and full screen, and
with a 3D switch that weaves it on the Odyssey.

> The screenshots show demo content: well-known games (Red Dead Redemption 2, Crysis, Palworld …) and films with a 3D release
> (Avatar, Gravity, Life of Pi …), with artwork and data from Steam and TMDB. Your library shows your own games and videos.

![Home](docs/images/0.5.0/home.jpg)

### The library
- **Home, Movies, Games** as tabs at the top; switching is instant (no reload). Settings sit behind the gear at the top right.
- **Window and full screen look the same.** The window is resizable, the picture runs edge to edge under the title bar, and the
  full-screen button sits next to minimise / maximise.
- **Box-art covers, title logos and full-size backgrounds** (Steam key art, TMDB). The selected cover and its logo come forward
  in 3D, and the pointer follows the depth under it.
- **3D switch** (D, or the switch at the top): off by default, on weaves the library on the Odyssey.
- **Layouts** (S): showcase, tiles, cross bar and coverflow.
- The active row is full size and the others are smaller, so half of the next row shows; the mouse wheel moves between rows.
- **Frosted glass** behind the controls at the top.
- OdySee Hub is now labelled **Beta**; the settings panel shows the logo.
- **German translation**: OdySee follows the Windows language (English or German); Settings → Tools → Language picks one.
- **Controller and keyboard**: Xbox controllers work everywhere (A play, B back, triggers switch tabs, View for 3D, Start for
  settings). The hint bar shows the buttons of whichever you used last (Kenney "Input Prompts", CC0).

![Games](docs/images/0.5.0/games.jpg)

### Games
- The first row is **"3D enabled Games"**: games OdySee can weave in the game, with their layer (Geo-11, OGL3D, VK3D, DX12_3D) on
  the info line. Online games with anti-cheat get no in-game layer.
- **Choose artwork** per game (cover, logo, background from the Steam client and Steam's store), **add games by hand** and
  **hide** titles (I opens a title's options).
- **Xbox app games** are found (Minecraft: Java Edition, Microsoft Flight Simulator, …) and start through their app link.
- **Rockstar games** start through their launcher (GTA V asked for it); an installer in the game folder is never started as the
  game.
- The game scan is much faster: listing the games took up to a minute with large game folders, now it takes under a second.

![Game options](docs/images/0.5.0/options.jpg)

### Movies
- Rows: Recently played, Recently added, **Native 3D**, Movies, Shows, Videos, 4K UHD, your top genres and 2D. Videos are
  everything TMDB does not know (clips, downloads from video sites); episodes from public broadcasters' media libraries are sorted
  into Movies or Shows.
- **3D layout found from the picture** (side by side / top and bottom, half or full) when the file name does not say it.
- **Tags** on every title: 3D layout, resolution, length, year, TMDB rating, genre.
- A **silent clip** of the selected video plays in the background, from 5–10 minutes in (setting: "Autoplay background").
- **A click opens the title's page**: Play / Continue / From the start, the info line, a short description, and for shows the
  seasons and their episodes.
- **The player remembers where you stopped**, and the tiles show how much is watched.

![Movies](docs/images/0.5.0/movies.jpg)

![A film's page](docs/images/0.5.0/details.jpg)

### 3D Player
- **One link bar**: paste a link (or press Ctrl+V anywhere on the page) and play; **Add to library** keeps it in the library.
- Open a file, the movie library and the player options are tiles below; links copied to the clipboard are offered.

![3D Player](docs/images/0.5.0/player.jpg)

### Settings
- One **Settings** panel for everything (Movie library, 2D → 3D, 3D Display, Picture, Tracking & Weaving, AR glasses, Depth
  models, Automation, Tools, Official Hub, Diagnostics), in the library's design and reachable in full screen too.
- **Onboarding** for new installs: hardware check, what you want to do, libraries set up.
- Geo-11 depth and convergence as absolute values; a per-game option to keep the Windows cursor for OGL3D / VK3D / DX12_3D.

![Settings](docs/images/0.5.0/settings.jpg)

### Known limits
- **Minecraft: Java Edition 26.x**: the OGL3D layer loads and the weaver starts, but the woven picture stays on the loading
  screen. Not working yet.
- **Microsoft Flight Simulator** (Xbox app): installed in Windows' protected app folder, so no in-game layer can be placed; only
  the 2D → 3D converter.
- The background worlds (moon, deep space, …) of the 3D library are switched off for now.

## 0.4.0
- Own in-game weaver for 64-bit Direct3D 11 / 12 games (incl. Geo-11, Unity, UE4, DirectX 9 via dgVoodoo2).
- 3D panel over the game (Ctrl+Alt+O): 3D on/off, swap eyes, Geo-11 depth and convergence, ReShade depth shader settings.
- SBS weaving for one app while it is full screen; 3D player links to any video page.
- Update check against GitHub releases with a one-click updater.

## 0.3.0
- First public release.
