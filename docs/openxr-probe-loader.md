# Offline D3D11 probe loader

Build in a fresh private directory with the repository's x64 MSVC and Windows SDK tools.

```powershell
./scripts/Build-OpenXRProbeLoader.ps1 -OutputDirectory (Join-Path $env:TEMP ([guid]::NewGuid()))
./scripts/Test-OpenXRProbeLoader.ps1
```

The build leaves only `openxr_loader.dll`. Keep this scripted fixture out of distribution, game directories and system search paths. It implements only the calls used by the production D3D11 host. Use one process per run.

## Controlled Unity player

Run `./scripts/Test-UnityOpenXRProbe.ps1` to compile the scene and editor code against local Unity 2019.4.31f1 references without starting Unity. The exclusive runtime worker can add `-RunPlayer` after other games and VR sessions have stopped. This creates a disposable Built-in Mono project, compiles the injector against that player, and puts the production D3D11 host and test loader beside the isolated executable. It uses no game saves, external runtime or OpenVR injector startup.

The player waits for eight scheduled pairs and the native completion of the last numbered frame. It verifies the drain, all four destruction results, matching display time and eight valid stereo readbacks. The runner retains logs and writes `result.json` with binary hashes under `evidence/unity-openxr-*` after a normal or nonzero player exit. A timeout keeps the project for inspection. This is controlled Unity evidence with scripted OpenXR calls only. It cannot qualify a SteamVR profile or a headset.

## Packaged injector mode

Build with `-IncludeOpenXRHost` and verify the archive with
`Test-DevelopmentDistribution.ps1`. Supply that zip to
`Test-UnityOpenXRProbe.ps1 -InjectorArchive <zip> -ArchiveSha256 <verified-hash> -RunPlayer`.
Keep the cycle switches off. The isolated player receives the packaged
BepInEx files, managed plugin and D3D11 host. The harness omits the two
OpenVR DLLs and supplies its own scripted loader by absolute path.

The observer runs after the plugin's LateUpdate. It never creates, pumps
or drains the owner in this mode. It checks selection of the tagged camera
over a higher-depth decoy, shifts the marker after each observed submission,
waits for completion of the eighth pair, then disables the plugin. Replay
with `Read-UnityOpenXRProbe.ps1 -Injected -Log <player.log> -ExitCode <code>`.
The BepInEx startup and cleanup messages in the Unity log must agree with
the independent observer and loader receipts.

### Packaged color matrix

Only the exclusive validation worker runs these commands. Use one verified
archive containing the managed and native changes from #144. Set `$zip` and
`$sha` to its path and independently verified SHA256. Run sequentially and
stop at the first failure. Leave all other cycle switches off.

```powershell
./scripts/Test-UnityOpenXRProbe.ps1 -InjectorArchive $zip -ArchiveSha256 $sha -ColorSpace Linear -RunPlayer
./scripts/Test-UnityOpenXRProbe.ps1 -InjectorArchive $zip -ArchiveSha256 $sha -ColorSpace Gamma -RunPlayer
```

Each invocation builds once, verifies the actual active color space in the
player and launches four isolated processes with the same hashed inputs.
The case ID 28 means the loader lists 29 **before** 28 to test preference.
Other IDs offer only that format.

| Case | Linear | Gamma |
| --- | --- | --- |
| 28 | Copy 28 | Copy 28 |
| 29 | Encode RGBA sRGB | Preserve RGBA codes |
| 91 | Encode BGRA sRGB | Pack BGRA codes |
| 87 | Refuse | Refuse |

The shader chooses raw RGBA bytes by camera X. Left is 32/128/192/73 and
right is 160/64/96/181. The loader checks each moving marker's position,
area, core pixels and black surround across eight projections. Its independent
expected Linear-to-sRGB triples are 99/188/225 and 208/137/165, with one byte of RGB
tolerance, reversed red and blue for 91 and exact alpha throughout.
Gamma requires the original codes exactly, in BGRA order for 91.
The receipt reports the actual swapchain format and final center samples in
storage order. Refusal requires stage 15, failure -26, no space, swapchain,
prediction or pair, then successful session and instance destruction.

Retain both evidence directories with their original receipts. Replay the
matrix with the independently verified archive hash used to run it.

```powershell
./scripts/Replay-UnityOpenXRColor.ps1 -LinearReceipt $linearResult -GammaReceipt $gammaResult -ArchiveSha256 $sha
```

Set the receipt paths to the two retained `result.json` files. Replay checks
the recorded artifact hashes and uses the recorded exit code for each case.
For offline checks run `Test-OpenXRProbeLoader.ps1`, `Test-UnityOpenXRColorReport.ps1`
and `Test-UnityOpenXRProbe.ps1` without player switches. WARP supplies synthetic
eye textures and cannot verify Unity shader compilation or camera output.

Unity 2019.4.31f1 Windows x64 Mono passed on the first injected run with
archive SHA256 `fb7f0c092454d3d29fe5aca51950675da4c55532a8982079149333334e68ddfe`.
The precommit build recorded source hashes in distribution.yaml. All eight
moving stereo pairs passed in 11 observer passes, final display time
88,888,888 ns. Disable drained tick 10 with all four destruction results
zero. The process exited zero. OpenVR was absent. This covers the scripted
Built-in route and disable callback only. External runtimes, title startup,
quit during submission and physical display behavior remain unverified.

## Player contract

Load the DLL by absolute path and retain that module reference through the final read. Give the same absolute path to the production host. The two probe exports use C linkage and cdecl.

```cpp
int ProbeBind(ID3D11Texture2D* bootstrap);
int ProbeRead(uint64_t* submitted, uint64_t* validPairs, uint64_t* lastDisplayTime, int* failure);
```

1. Before starting the owner, call ProbeBind once with a live texture. It reads the adapter LUID without touching the immediate context or retaining the texture.
2. Use DXGI_FORMAT_R8G8B8A8_UNORM (28). Allow a tick for IDLE before READY, then SYNCHRONIZED, VISIBLE and FOCUSED on successive polls. The owner creates and reads the two-slice image on the session device. Each prediction advances 11,111,111 ns. Both views have identity rotations, x positions of -0.032 and +0.032 m, zero y and z, and symmetric 45-degree half angles.
3. Stop and verify host drain before calling ProbeRead. Both functions return 1 on API success and 0 on refusal. Require a successful read, clean host status, zero failure, positive submitted count, validPairs equal to submitted, and lastDisplayTime matching the last projected prediction. Empty ends after location count toward neither frames nor time. The first failure persists across subsequent frames.

| Failure | Meaning |
| --- | --- |
| 0 | No detected failure |
| 1 | Configuration mismatch |
| 2 | Call order, frame identity or image protocol mismatch |
| 3 | Projection metadata mismatch |
| 4 | D3D11 resource or readback error |
| 5 | Left slice pixel mismatch |
| 6 | Right slice pixel mismatch |

## Evidence and limits

Each image wait clears both slices. A projection requires one acquire, a 1 ms wait and one release, the original poses and fields of view, local space and full 256 by 256 rectangles at array indices 0 and 1. End-frame synchronously copies to staging and maps each slice respecting row pitch.

For the white 0.08 by 0.08 by 0.01 m box at Unity depth 0.4 m, the near face spans about 26 pixels. The check requires 576 to 784 white pixels per eye and centroids within two pixels of (138, 128) and (117, 128) plus a horizontal offset. The marker moves from -14 to +14 pixels in four-pixel steps over eight scheduled pairs. Each projection advances this sequence. A repeated pair from the previous frame fails the position check. A centered 21 by 21 core must be white and pixels outside a 31 by 31 box must be black. RGB thresholds are 224 and 16. Alpha is ignored.

The test builds the actual UGEVR.OpenXR.dll and feeds synthetic CPU-generated squares through its event and queue exports on WARP. Separate runs cover valid, swapped, blank-right, stale and duplicated-left input, abandonment on tick and stop, and failure persistence. This proves the native transfer and inspection path only. The standalone player check below adds Unity rendering coverage.

## Controlled Unity 2019.4.31f1 player

Run `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Test-UnityOpenXRProbe.ps1 -RunPlayer`
in an isolated session. Inspect `evidence/<run>/player.log` for host status
before drain and cleanup status separately. Check `passed` in new receipts. File presence alone cannot establish success.
The reader retains the first player error, the pre-drain snapshot and
cleanup evidence independently. Here `drained` requires a single clean
snapshot with all four destroy results zero. A failed projection can
still have clean shutdown. A success marker alone is insufficient.

Run `powershell -NoProfile -File scripts/Test-UnityOpenXRProbeReport.ps1`
for offline fault controls. For retained logs, use
`./scripts/Read-UnityOpenXRProbe.ps1 -Log <player.log> -ExitCode <observed-code>`
with the recorded process exit code. This reads the log without launching
Unity or changing evidence. It checks the scripted prediction period and
tick bounds. Pixel validation remains in the scripted loader.

- `unity-openxr-d914a8892e0b4b65982b17427ed1b24c` failed at tick 2
  with WriteFailed. Both 256 by 256 eye textures had DXGI format 27.
  The host requested a session restart and color destruction returned -1.
  See [linear eye encoding](openxr-d3d11-transfer.md).
- `unity-openxr-795cd33a35a24d0291d6327fe2f069d1` refused a completion
  at tick 24 with frame 23 skipped. All four destroy calls succeeded.
  The [scheduler](openxr-d3d11-scheduler.md) now waits for the preceding
  tick before taking another prediction.
- `unity-openxr-3382e90802054e768a0ce8712a5c0a0c` passed on D3D11
  with the scripted loader. Eight projections passed the pixel and identity
  checks in 35 Unity passes. The last projected display time was 88,888,888 ns.
  Shutdown skipped the unused prediction at tick 10 and drained with all
  four destroy calls returning zero.

This exercises one controlled Built-in player. A real OpenXR runtime,
game integration, runtime timing and physical headset behavior remain unverified.

## Opt-in focus cycle

Add `-FocusCycle` to `scripts/Test-UnityOpenXRProbe.ps1 -RunPlayer`
and to the offline report reader for this route. The default route keeps
its original startup states. The focus fixture uses the same eight moving
markers, production Built-in owner and post-drain pixel checks.

After four projections the scripted loader leaves FOCUSED. It requests a
projection in VISIBLE, marks the next frame non-rendering in SYNCHRONIZED,
requests another projection in VISIBLE and returns to FOCUSED for two
more projections. The non-rendering period must end without locating,
acquiring or submitting a layer. The owner must preserve its generation
and skip exactly that period in both frame numbers and predicted times.
The loader counts actual projections and empty ends separately.

Run `unity-openxr-d49290b70692431597f76c6dc3eb0fab` passed on the
controlled Unity 2019.4.31f1 Built-in D3D11 player. Generation 1 delivered
eight validated pairs in 33 passes. The last projection was at 99,999,999 ns.
The unused prediction drained at tick 11 with all four destroy results zero.
The report reader rejected this log when the focus option was omitted.

The offline WARP contract additionally stops in the non-rendering gap
and requires zero resumed pairs. It checks refusal of the prior frame
identity and detects stale eye pixels on the first returning projection.
This exercise covers rendering across scripted session states. It does
not establish action focus, external runtime behavior or headset recovery.

## Opt-in session restart

Use `-RestartCycle` on both the controlled player runner and the report
reader. Select only one cycle per process. The restart script follows
the focus fixture through its first non-rendering frame, then emits
STOPPING and IDLE. Neither tick may issue a prediction. The owner ends
the running session once. READY begins a second running interval on
the same session handle. READY and SYNCHRONIZED both request empty
frames before VISIBLE restores rendering and FOCUSED follows.

The WARP contract rejects a submission with the previous generation
even when the new frame number and display time match. Stopping in
IDLE must prevent a second begin and any resumed projections.

Controlled Unity 2019.4.31f1 Built-in D3D11 run
`unity-openxr-a21dbf0110244f50bac2e109d80b93b0` passed eight moving
stereo pairs in 39 passes. Five pairs used generation 1 and three used
generation 2. The scripted loader counted two begins, one end and three
empty non-rendering frames. The last projection used 122,222,221 ns.
The unused prediction drained at tick 15 with four successful destroys.
Default and focus-only readers refused this log. This covers a scripted
stop and resume on one session handle. Instance replacement, device
loss, external runtime behavior and physical acceptance remain separate.

## Opt-in resize by replacing the owner

Select `-ResizeCycle` on the controlled player runner and the report
reader. The first Built-in owner renders four 256 by 256 pairs. After
the last projected frame completes, the probe drains the owner, checks
all four destroy results, confirms release of both old Unity eye targets,
and verifies the original pixel count and desktop camera restoration.
Only then can the pinned scripted loader advertise a height of 320
for a fresh instance. The second owner allocates distinct Unity eye
objects and renders four more pairs. The fixture keeps the original
device, display clock, moving marker sequence and cumulative readbacks.

The 256 by 320 target keeps the same horizontal projection. Its marker
must contain 720 to 952 white pixels with a solid 21 by 27 core. Pixels
outside a 31 by 37 box must be dark. The vertical centroid must be
within two pixels of row 160. Both owner drains must finish at local
tick 6 with the unused prediction skipped and all destroys successful.

Controlled Unity 2019.4.31f1 D3D11 run
`unity-openxr-07e44c768ddf40a7a3d46d82d6fc12a9` passed eight pairs in
38 passes across generations 1 and 2. Last projected time was 99,999,999 ns.
Only the resize reader accepted the log. The WARP tests separately checked
the single-owner slot, late callbacks, stale frame generation and refusal
of old-size sources without modifying either destination slice.

This is explicit owner replacement in a controlled player. It does not
exercise in-place resizing, device replacement or an external runtime.

## Standalone packaged session loss on a85896f

Use the packaged injector mode with -SessionLoss and no other cycle.
The private loader emits XR_SESSION_STATE_LOSS_PENDING only after it
validates the first projected pair from each owner. It permits a second
instance after ordered destruction of the first. The second marker has a
different position. No system loader, OpenVR DLLs or game files are used.

One Windows x64 Unity 2019.4.31f1 Mono Built-in D3D11 player passed in 13
observer passes, exit zero. The first loss retired generation 1 and the
plugin created one replacement. Generation 2 used new eye textures. Both
owners submitted frame 2 at 11111111 and 22222222 ns respectively. Both
losses occurred at tick 3 with stage 9 and invalidated generation zero.
Both the host log and the observer confirmed zero results for color, space,
session and instance teardown each time. The expected second refusal was
logged as an error. Three terminal observations confirmed the plugin
stayed stopped with no OpenVR modules. This covers scripted post-submit
state loss only. No external runtime or headset was tested.

| Artifact | SHA256 |
| --- | --- |
| Development zip | ef341dd9e222dc73326d0c69d718972380e5b7e07cd878cf2cb7134d3a7f9f1a |
| UnityVRInjector.dll | 618ce1d0acd2df820cfe1560a00c8772ea3798a896ff688730ff6e0ae850ffac |
| UGEVR.OpenXR.dll | 0036de4dbb55f71503c6ae9785f62f4ca489ef5a78c657bb59a650e7ed991b29 |
| Scripted loader | 460118807dbf85017c6e79b36a42c6c2fbf3f02f6258ab2760bebdd0afa1d21f |
| Player log | fe8ae6e21f0a358b9f8a797fb2e022c58c9068cecefedd16f1dc96aeb4e617b1 |

For offline replay set $evidence to the retained run directory.

~~~powershell
$receipt = Get-Content -Raw "$evidence/result.json" | ConvertFrom-Json
foreach ($item in $receipt.logs.PSObject.Properties) {
    if ((Get-FileHash -LiteralPath "$evidence/$($item.Name)").Hash -ne $item.Value) { throw $item.Name }
}
./scripts/Read-UnityOpenXRLoss.ps1 -Log "$evidence/player.log" -ExitCode $receipt.exitCode
./scripts/Test-UnityOpenXRLossReport.ps1
~~~

Test-OpenXRProbeLoader.ps1 exercises the two native lifetimes on WARP.
The packaged player supplies the independent proof that the injector
decides when to replace and when to stop.

## Packaged color matrix result at 9ea4534

This historical matrix predates Gamma fallback. Its two Gamma sRGB
refusals remain evidence for the original version only. Replay historical
receipts with the original reader. The new Gamma cases have offline WARP
coverage and still need a separately authorized player run.

One Windows x64 Unity 2019.4.31f1 Mono Built-in D3D11 build per color
space ran the four offers in order. All eight player exits were zero.
Each accepted format produced eight validated pairs and four successful
destroy results. Each expected refusal produced zero pairs and destroyed
the session and instance successfully. Replay accepted both receipts
against the same verified IncludeOpenXRHost archive.

| Color space | 28 | 29 | 91 | 87 | Build and run |
| --- | --- | --- | --- | --- | --- |
| Linear | Copy | RGBA sRGB encode | BGRA sRGB encode | Refused | 53.10 s |
| Gamma | Copy | Refused | Refused | Refused | 44.32 s |

Packaging took 17.85 s. Distribution verification took 304.28 s and
checked 74 hashes along with packaging, deployment and controller behavior.
The archive and replay output are retained as `X:\u43color-9ea4534.zip`
and `X:\u43color-9ea4534-replay.json`.

| Artifact | SHA-256 |
| --- | --- |
| Archive | `8c7acf58a04b9b42239e25304cb3b82de5698d7654ff95190474001d77379ce9` |
| Linear receipt in `evidence/unity-openxr-f62e379b8236479191609d30b1c1f2a5` | `aaaeda1747c3143d77d3bbd9bcdc01d6ac0790ec0064d72649ec354127cae078` |
| Gamma receipt in `evidence/unity-openxr-a9e87534917747ab9d6df33c06d4a344` | `dd659024b2c7011126e97fd73ef33e283ddf1485f72e2c2ebc6b2003dd30eedf` |

This result covers format selection, conversion and cleanup on the private
scripted loader in the controlled Built-in player. External runtime and
physical headset acceptance remain deferred.
