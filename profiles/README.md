# OdySee open game profiles

One JSON file per game (`<id>.json`). OdySee Hub loads this folder first, then `%APPDATA%\OdySee\profiles\` (user and imported profiles, which win on the same `id`).

Only add data you produced or that is openly licensed. Third-party lists (e.g. Samsung's GameInfo) are imported **locally** with `odysee games import-samsung` and never committed here.

```json
{
  "id": "portal-2",
  "title": "Portal 2",
  "match": { "steamAppId": 620, "epicAppName": null, "gogId": null, "exe": ["portal2.exe"] },
  "modes": [
    { "type": "geo11", "fix": "portal-2", "iniOverrides": { "Stereo": { "separation": "45" } } },
    { "type": "reshade-depth", "shader": "Rendepth.fx", "technique": "Rendepth@Rendepth.fx", "proxyDll": "dxgi.dll", "preset": { "Depth_Strength": "1.0" } }
  ],
  "graphics": { "fpsCap": null, "vsync": false, "fullscreen": "borderless" },
  "source": "own testing",
  "testedOn": ["Samsung Odyssey 3D G90XF"],
  "notes": "free text"
}
```

| Field | Meaning |
|---|---|
| `match` | Steam app id / Epic AppName / GOG id, plus exe names (a bare name is searched up to 5 levels deep; a relative path is allowed) |
| `modes[]` | in priority order. `type`: `geo11`, `reshade-depth`, `native-sbs`, `samsung-hub`, `sbs-player` |
| `geo11.fix` | folder name inside the user's Geo-11 fix library |
| `geo11.iniOverrides` | `d3dx.ini` section → key → value |
| `reshade-depth.*` | effect file, technique, injection DLL name, preset values |
| `samsung-hub.tier` / `args` | `Ultimate` (native Odyssey 3D support, e.g. `-Odyssey3DForceEnabled=true`) or `Normal` (UEVR) |
| `graphics` | hints only; `null` = leave the game alone (no forced 60 fps / VSync) |
| `testedOn` | displays the profile was verified on |
