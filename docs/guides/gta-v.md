---
title: GTA V in 3D
match: steam:271590, exe:GTA5.exe
---
GTA V runs in true stereo with wiz3D: the game draws a picture for each eye and wiz3D weaves them for the Odyssey. Story Mode only: for 3D, OdySee starts the game without BattlEye, and GTA Online needs BattlEye.

## Connect the Odyssey's USB cable
The cable from the monitor's USB upstream port to the PC carries the eye tracking. Without it the picture stays flat.
<!-- check: odyssey.usb -->

## Download wiz3D
wiz3D is the stereo layer OdySee uses first (about 45 MB from GitHub, LGPL-2.1). OdySee keeps it up to date afterwards.
<!-- check: wiz3d.downloaded -->
<!-- action: wiz3d.download | Download wiz3D -->

## Install the GTA V fix for wiz3D
GTA V's Social Club overlay makes its own Direct3D device, and the stock wiz3D build wraps that one too, so the game crashes. This build of wiz3D leaves the overlay alone (about 7 MB from OdySee's GitHub). OdySee uses it only for GTA V, until the fix is part of wiz3D itself.
<!-- check: wiz3d.gtafix -->
<!-- action: wiz3d.gtafix | Install the fix -->

## Play in 3D
Press Play in 3D. OdySee sets GTA V to DirectX 11 with its Stereo 3D option on and TXAA off, starts it through Steam without BattlEye, and puts everything back afterwards. The first screen is GTA V's news page: choose Story Mode at the bottom.
<!-- action: play | Play in 3D -->

## Adjust the depth
In the game, Ctrl+Alt+O opens OdySee's panel: depth, convergence and wiz3D's presets as sliders. The values are kept for the game.
