# Changelog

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
