# Game compatibility: which 3D layer OdySee uses

OdySee picks a 3D layer for every installed game (Steam, Epic, GOG) and shows it as a badge in **Games**.

**Order: best first, AI last.**

| Badge | Layer | For | Bits | How |
|---|---|---|---|---|
| ★ **Native (Samsung)** | Samsung's own support | games on Samsung's Odyssey 3D Hub list | — | started through Samsung's Hub (profile type `samsung-hub`, imported locally from Samsung's `GameInfo.json`) |
| ⬡ **Geo-11** | geo-11 (3DMigoto lineage) + SRWeave | DirectX 11, Unity, Unreal Engine 4, DirectX 9 | 32 / 64 (UE4: 64) | real stereo from the geometry; SRWeave (`dxgi.dll`) weaves it through the LeiaSR runtime. Unity: the Universal Fix include that matches the game's Unity version. UE4: Universal Fix 2 with `-dx11`. DirectX 9: dgVoodoo2 2.79.1 (D3D9 → D3D11; `dgVoodoo.conf`: D3D11 output, desktop resolution, 4 GB VRAM, no watermark) |
| ≋ **OGL3D** | `opengl32.dll` proxy | OpenGL | 32 / 64 | renders both eyes and weaves itself |
| ≋ **VK3D** | `vulkan-1.dll` proxy | Vulkan | 64 | generic stereo without a game fix (`[Generic]`), per-game fixes in `profiles\` |
| ≋ **DX12_3D** | `d3d12.dll` proxy + DXC | DirectX 12 | 64 | DLSS reaches only one eye: use FSR / XeSS |
| 💡 **AI 2D → 3D** | OdySee's real-time converter | anything | — | depth estimated by the AI model, woven by OdySee's own weaver. **Last resort**: no real geometry, slight lag behind the picture |

## How a game's layer is decided

1. **Samsung's list:** a `samsung-hub` profile makes the game **Native**.
2. **Community list:** the Geo Gaming Hub candidate list (2,014 games, PCGamingWiki data and community status) names the game's method. The list is loaded **at run time from the downloaded layer pack**, not shipped with OdySee.
3. **The exe itself** (`Geo11Setup.Detect`, `LayerAdvisor`):
   * **Unity:** `UnityPlayer.dll` / `<exe>_Data`, with the version from `UnityPlayer.dll` or the data files' header.
   * **Unreal:** the `*-Win64-Shipping.exe`, also behind launcher stubs such as Palworld.exe → Pal\Binaries\Win64\…. The engine version decides between the UE4 fix (4.x) and DX12_3D (5.x).
   * **PE import and delay-import tables:** `d3d11`/`dxgi`, `d3d9`, `d3d12`, `vulkan-1`, `opengl32`.
     * If the exe imports none, the DLLs next to it count. Example: Cities in Motion, where `GSystem.dll` imports `OPENGL32.dll`.
     * API wrappers such as `ddraw.dll`, `dinput*.dll`, `dsound.dll` and `winmm.dll` are ignored. GOG's DirectDraw wrapper for RollerCoaster Tycoon is not a 3D game.
   * **APIs loaded at run time,** only named as strings. Example: Guild Wars 2 loads `d3d11.dll` with LoadLibrary.
   * **Several APIs:** the one the exe names most is its main renderer. Example: Transport Fever 3, Vulkan ≈ 350 vs OpenGL ≈ 60 → VK3D.
4. **Anti-cheat** (EasyAntiCheat, BattlEye, GameGuard, XIGNCODE, Vanguard, EA Anti-Cheat …) in or above the game folder:
   * no DLL wrapper (OGL3D, VK3D, DX12_3D), because files in the game folder can get online accounts banned;
   * geo-11 only with a warning;
   * otherwise AI.
5. **Order:** geo-11 before the wrappers. 32-bit games cannot use VK3D or DX12_3D. Anything left falls back to **AI 2D → 3D**.

## Packages

All layers except Native and AI come from the **Geo Gaming Hub** release ([github.com/nautymac/GeoGamingHub](https://github.com/nautymac/GeoGamingHub), v0.1.5, SHA-256 pinned), downloaded on request under *Settings → Tools → 3D layers* into `%LOCALAPPDATA%\OdySee\tools\GeoGamingHub`.

* **What it contains:** geo-11 (geo-11 team), the Unity / UE4 Universal Fix, dgVoodoo2 (Dege), SRWeave, OGL3D and DX12_3D (MIT), VK3D (licence not stated), DXVK (zlib).
* **Not in OdySee:** none of it is bundled or committed.
* **During play:** OdySee copies the files into the game folder only for a game session. It uses a journal, so every change is undone afterwards, also after a crash.

All wrappers find Samsung's LeiaSR runtime in `C:\Program Files\LeiaSR\Platform\bin` by themselves, so Samsung's Odyssey 3D Hub must be installed.

## Lists

* **Games tab:**
  * badge, API / engine and reason for every installed game, sorted by support level;
  * *Play in 3D* uses the recommended layer, with the alternatives in the menu.
* **`odysee games compat [file.md]`:** writes the full list to `%APPDATA%\OdySee\compatibility.md`. It contains every installed game with its layer, plus the community list mapped to OdySee's layers. The file stays local, because the community data and your library are not part of the repository.
* **Verified on the Odyssey 3D:** added here as games are tested.

| Game | Layer | Result |
|---|---|---|
| — | — | (hardware tests pending) |
