# PowerWash Simulator IL2CPP loader witness

This opt-in plugin observes BepInEx chainloader delivery on the exact Steam
1290000 build 20240979 byte set. The pinned EXE, engine, GameAssembly,
metadata and boot file came from the read-only staged inspection. Generic
controller launch remains unavailable for IL2CPP. The witness does not claim
active URP, D3D11, D3D12, an XR session, retained Unity API callability or
stereo delivery.

## Retail URP stereo experiment

After the exact Steam copy generates its BepInEx 6 pre.1 wrappers, run
`BuildStereo.ps1` with the staged game path, a fresh X: output directory,
the loader Mono framework references and the Roslyn csc.dll path. The build
reads that copy's generated wrappers and writes a separate three-file
overlay. It does not start Unity or install the overlay.

The earlier loader witness never reads pipeline state. Its nonce also has
to be passed explicitly; a BepInEx “Loading” line alone does not show its
nonce-qualified marker. This experiment has a separate
`-ugevr-powerwash-pipeline-probe <nonce>` mode that reads the active asset
from an injected LateUpdate when a real main camera is available. Use
`-ugevr-powerwash-stereo <nonce>` only with an independently admitted
private SteamVR simulator, original player Job and isolated saves.

Stereo mode requires actual D3D11 and a typed URP asset with no active
game XR loader. The plugin reads opt-in from the original Win32 process
command line and reports load, opt-in, component attachment and first
LateUpdate separately. It renders two detached copies of the base camera,
requires the exact generated URP begin/end callbacks for each eye, and
uses the existing D3D11 bridge under the app-key and simulator-serial
checks. The Steam build requires the exact `steam.app.1290000`
Scene key for the current PID, as observed in the private server and
client logs. The plugin reports the admission stage and original native
error codes. It keeps every eye texture to process exit and stops submission
after 30 accepted pairs. The probe reports app-side pose, submit and
bridge-drain evidence. Compositor pixels, HUD, input, overlay cameras
and clean app exit require separate observations.

Steam build 20240979 on Unity 2020.3.48f1 produced 30 accepted
two-eye submissions on D3D11 with the live URP camera and the exact
retail Scene key. The app reported 33.62 submitted pairs per second
and bridge drain. The original supervisor returned failure after
SteamVR shutdown reported remaining processes. Its final check showed
zero strays and restored save isolation. This establishes the
application submission path for that run. Independent compositor
output and full runtime qualification remain unverified.

## Candidate loader and evidence

Use the official x64 `BepInEx_UnityIL2CPP_x64_6.0.0-pre.1.zip`, SHA-256
`b5ac213ee70b029bda1353a82b067d89709ec1a55ec9b775779c2813f3d84212`.
Its `doorstop_config.ini` targets `BepInEx\\core\\BepInEx.IL2CPP.dll` and
the bundled Mono runtime. The existing hosted chart targets a different
loader and runtime ABI. The PowerWash community identifies pre.1 as a
candidate. A separate Windows Store report documents chainloader faults,
so exact Steam compatibility still needs its own boot receipt.
[Official release](https://github.com/BepInEx/BepInEx/releases/tag/v6.0.0-pre.1),
[PowerWash community example](https://github.com/SWCreeperKing/PowerwashSimAP#how-to-install),
[Windows Store issue](https://github.com/BepInEx/BepInEx/issues/1316).

The witness compiles against the archive's `BepInEx.Core.dll`,
`BepInEx.IL2CPP.dll`, `UnhollowerBaseLib.dll` and bundled Mono
`mscorlib.dll`, `System.dll`, `System.Core.dll`, and `netstandard.dll`.
Use an x64 build host and compile with references only. The source does not
depend on generated game wrappers. `ProbeChecks.cs` runs using only the
identity helper and a disposable file.

## Startup-only qualification

The actual runtime requires a separate approved disposable Steam and Windows
identity and an original process/Job receipt. Preserve the READY staged copy.
Review loader overlay and save/cloud rollback in a separate disposable copy
before the GPU validator starts anything. FuturLab documents a preference
location under the Windows LocalLow save tree. A different EXE directory
alone does not isolate it. [FuturLab's PC guide](https://futurlab.freshdesk.com/support/solutions/articles/204000072456-pc-crash-master-troubleshooting-guide).

For a no-download loader boot, preseed the complete verified
`2020.3.48.zip` base library bytes under `BepInEx/unity-libs` in the
disposable copy. Set `UnityBaseLibrariesSource =` in the `[IL2CPP]`
section of the private `BepInEx/config/BepInEx.cfg`. Leave `UnityVersion`
empty and use the archive's unchanged bootstrap configuration. The loader
skips fetching and replacing the preseeded base libraries when the source is
empty. A fresh absent `BepInEx/unhollowed` still triggers generation before
plugins load. That generation writes to the disposable copy and requires
explicit authorization. [Pinned preloader generator](https://github.com/BepInEx/BepInEx/blob/v6.0.0-pre.1/BepInEx.IL2CPP/ProxyAssemblyGenerator.cs).

Only the validator, under the exact approved title startup route, may pass
`-ugevr-powerwash-loader-probe <32 lowercase hex nonce>`. Require one
`UGEVR_POWERWASH_CHAINLOADER` marker matching the nonce, original process ID
and creation time. A wrong file pin, missing or conflicting marker, nonzero
exit or unresolved cleanup fails. The marker proves that BepInEx called the
plugin after its preloader reached Unity version family 2020.3.48. It does
not prove a healthy graphics callback, a particular graphics API, or a VR
runtime. Keep input, headset, camera, and renderer attachment outside this
startup-only stage.
