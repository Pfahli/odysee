# OdySee developer guide: control the Odyssey 3D from your game or app

`OdySee.Core` is an **unofficial** library built from the reverse-engineered Odyssey 3D Hub 1.6.1. It gives you four independent control paths:

| Path | Namespace | Needs | Use it for |
|---|---|---|---|
| **MTK proxy bus** | `OdySee.Proxy` | `mtkDeviceProxy.exe` from the official Hub install (started automatically or by you) + USB upstream cable | Panel 3D flag on/off, PIP, pivot, "source can do 3D", FW-pending notifications |
| **SR platform lens hint** | `OdySee.Sr` | LeiaSR Platform installed (`SRService`) | The *cooperative* way to request 3D: SRService and the weaver stay in sync |
| **DDC/CI** | `OdySee.Ddc` | DDC/CI enabled in the OSD (default) | Brightness, contrast, RGB gain, input, picture mode, power |
| **Direct SCSI** (experimental) | `OdySee.Usb` | admin, the monitor's MTK USB function | Same E9 60/61 commands without the proxy (and the future Linux path) |

Plus diagnostics: `OdySee.Diagnostics.UdpTraceListener` (the proxy's debug mirror), `OdySee.Emulation.ProxyEmulator` (a fake monitor for CI/tests) and `OdySee.Hub.HubPipeClient` (talks to the official service).

> **Rendering is not part of this library.** Stereo weaving (interlacing the views for the lenticular lens and the tracked eye positions) is done by Leia's SR SDK (`CreateDX11Weaver` / `CreateDX12Weaver` / GL / Vulkan). OdySee covers what Leia's SDK *doesn't*: monitor state, the 3D flag, picture settings and Hub interop. See `docs/research/01-ecosystem-and-references.md` for weaving references (StereoLoom, DisplayXR leia plugin).

## 1. Quick start (C#, .NET 6+ / net10.0)

```csharp
using OdySee.Proxy;

// The proxy normally runs when the official Hub runs. Otherwise start it (no args = production mode).
if (!HubInstallation.ProxyRunning) HubInstallation.StartProxy();

using var monitor = new ProxyClient("MyGame");          // joins bus RHub2LFD as node "MyGame"
monitor.StateChanged += s => Console.WriteLine(s);      // live PIP / pivot / 3D / power notifications

if (await monitor.CheckDeviceAsync() == true)
{
    bool? on = await monitor.Set3DAsync(true);          // lens ON; returns the confirmed state
    // ... run your 3D content ...
    await monitor.Set3DAsync(false);
}
```

* Your node gets a **copy** of every monitor notification. The official Hub keeps working next to you.
* Pick a unique node name (≤ 63 ASCII chars). `RHub` and `LFD` are reserved.
* `MonitorState.Source3DCapable == false` means the current input can't show 3D (wrong input, not UHD …): tell the user instead of failing silently.
* `MonitorState.Pip` / `Pivot` / `FirmwareUpdatePending` explain why 3D is blocked. These match the official error popups (`PIP_MODE`, `PORTRAIT_MODE`, `3D_NOT_AVAILABLE_DURING_UPDATES`).

### Watchdog
The proxy has a watchdog (`PC2MON:CMD:wakeupWatchdog <ms> <mode>`). If your app wants to keep 3D on while it runs and have it **fall back to 2D automatically if it crashes**, kick the watchdog:
```csharp
monitor.SetKeepAlive(periodMs: 2000, watchdogMs: 5000);   // mode 3 = keep 3D
```
*(The expiry behaviour still needs confirming on hardware; see docs/re/01 §10.)*

## 2. Cooperative 3D via the SR platform

```csharp
using OdySee.Sr;
if (SrPlatform.IsAvailable)
{
    using var sr = new SrPlatform();   // newSRContext + createSwitchableLensHint + initializeSRContext
    sr.EnableLens();                   // lensEnableHint
    // keep `sr` alive while you want 3D; Dispose releases the hint
}
```
If you already use Leia's C++ SDK, use its `SwitchableLensHint` directly. This is the same object.

## 3. Picture settings via DDC/CI

```csharp
using OdySee.Ddc;
foreach (var m in DdcMonitor.Enumerate())
using (m)
{
    var caps = m.GetCapabilities();                  // parsed MCCS string
    if (caps.VcpCodes.ContainsKey(Vcp.Brightness)) m.Set(Vcp.Brightness, 80);
    var mode = m.Get(Vcp.DisplayApplication);        // picture mode 0/2/3/5
}
```
The Odyssey 3D advertises: 02 04 05 08 **10** **12** 14(05 08 0B 0C) 16 18 1A 52 **60**(11 12 0F) AC AE B2 B6 C6 C8 C9 **D6**(01 04 05) **DC**(00 02 03 05) DF FD (docs/re/04).

## 4. Unity

The `OdySee.Core` sources are kept at **C# 9** with no package dependencies:
1. Copy `src/OdySee.Core/**/*.cs` into `Assets/Plugins/OdySee/`, or build `OdySee.Core.dll` and drop it in.
2. Player settings: **Allow unsafe code** on. Platform: Windows x64 (Mono or IL2CPP).
3. Use `ProxyClient` from a `MonoBehaviour`. Its events fire on a background thread, so marshal to the main thread (for example a `ConcurrentQueue` drained in `Update`).

```csharp
public class Odyssey3D : MonoBehaviour
{
    OdySee.Proxy.ProxyClient _c;
    async void Start() { _c = new OdySee.Proxy.ProxyClient("MyUnityGame"); await _c.Set3DAsync(true); }
    async void OnApplicationQuit() { await _c.Set3DAsync(false); _c.Dispose(); }
}
```
For weaving in Unity use Leia's Unity SDK (the Hub itself ships LeiaUnity **3.2.15**, docs/re/03 §5).

## 5. C / C++ / Unreal / any language: implement the bus yourself

The protocol is small, so you don't need .NET. To flip 3D from C (Win32):

```c
// 1) open the proxy's inbox queue
HANDLE sem = CreateSemaphoreA(NULL, 0, 32, "Local\\p2pSemaphore_LFD");
HANDLE mtx = CreateMutexA(NULL, FALSE, "Local\\p2pMutex_LFD");
HANDLE map = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, 0x4218, "Local\\p2pSharedMemory_LFD");
int32_t* q = (int32_t*)MapViewOfFile(map, FILE_MAP_ALL_ACCESS, 0, 0, 0x4218);

// 2) enqueue one framed message
const char* msg = "[BEGIN(1):LEN(22)] PC2MON:CMD:Set3dFlag 1 [END(1)]";
WaitForSingleObject(mtx, INFINITE);
int cap = q[2], cnt = q[5], w = q[3];
if (cnt == cap) q[4] = (q[4] + 1) % cap; else q[5] = cnt + 1;
uint8_t* slot = (uint8_t*)q + 0x18 + w * 0x210;
*(uint64_t*)slot = GetTickCount64();
*(int32_t*)(slot + 8) = (int32_t)strlen(msg);
memcpy(slot + 12, msg, strlen(msg));
q[3] = (w + 1) % cap;
ReleaseMutex(mtx);
ReleaseSemaphore(sem, 1, NULL);
```
To receive replies, register a node name in `Local\p2pHubSharedMemory_RHub2LFD` (layout in docs/re/01 §2.1) and read your own `Local\p2pSharedMemory_<name>` queue. The C# `OdySee.Bus.TransHub` is the reference implementation (≈ 300 lines).

In Unreal, wrap this in a `UGameInstanceSubsystem` that flips 3D on `BeginPlay` and off on `EndPlay` / crash (watchdog).

## 6. CLI for scripting

```
odysee probe            # environment, buses, DDC monitors, USB candidates
odysee status           # proxy / device / 3D
odysee 3d on|off|get
odysee watch            # live notifications
odysee trace            # proxy UDP debug log
odysee ddc caps 0 | ddc set 0 10 70
odysee emulate          # fake monitor on the bus: develop without hardware
```

## 7. Testing without hardware
`odysee emulate` (or `new ProxyEmulator()`) runs a software monitor + proxy that behaves like the decompiled one, including the power-on snapshot, pivot changes and power off. `src/OdySee.SelfTest` runs 26 checks against it with no NuGet dependencies.

## 8. Ground rules
* The official Hub is still needed for `mtkDeviceProxy.exe` / `CLIBMTKUSB.dll` (Samsung binaries, not redistributable). OdySee only *talks* to them.
* Never send firmware through `CLIBMTKUSB!SendBinFile` from your own code.
* Everything here is unofficial. Keep a fallback path for when the monitor or proxy is absent.
