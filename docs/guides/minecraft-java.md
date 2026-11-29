---
title: Minecraft in 3D
match: name:Minecraft, exe:javaw.exe
---
Minecraft: Java Edition runs in true stereo with the StereoCraft mod: Minecraft draws a picture for each eye side by side and OdySee weaves them for the Odyssey. Everything lives in its own launcher profile "OdySee 3D", so your normal Minecraft stays as it is.

## Connect the Odyssey's USB cable
The cable from the monitor's USB upstream port to the PC carries the eye tracking. Without it the picture stays flat.
<!-- check: odyssey.usb -->

## Install the Fabric Loader
StereoCraft is a Fabric mod. Download the Fabric installer from fabricmc.net, choose Client, your Minecraft version and Install (untick "Create profile", OdySee makes its own).
<!-- check: minecraft.fabric -->
<!-- action: url:https://fabricmc.net/use/installer/ | Open fabricmc.net -->

## Get StereoCraft and Sodium
OdySee downloads the versions for your Minecraft from Modrinth into the profile's own mods folder: StereoCraft (LGPL-3.0) and Sodium, which it needs.
<!-- check: minecraft.mods -->
<!-- action: minecraft.mods | Download the mods -->
<!-- action: folder:minecraft.mods | Open the mods folder -->

## Create the "OdySee 3D" profile
OdySee adds the profile to the Minecraft Launcher with its own game folder, a copy of your settings and your worlds linked in. The launcher's profile list is saved as a backup first.
<!-- check: minecraft.profile -->
<!-- action: minecraft.profile | Create the profile -->

## Side by side for OdySee
StereoCraft is set to side by side at half width, the picture OdySee weaves.
<!-- check: minecraft.sbs -->
<!-- action: minecraft.sbs | Set it -->

## Play in 3D
Press Play in 3D: the Minecraft Launcher opens. Choose "OdySee 3D" under Installations and Play; the launcher warns about a modified installation once. OdySee weaves the picture as soon as the game window is up.
<!-- action: play | Play in 3D -->
