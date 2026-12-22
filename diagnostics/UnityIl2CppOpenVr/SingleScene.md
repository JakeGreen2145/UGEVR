# Isolated single-Scene tools

The supervisor uses the existing provider-free private SteamVR input packet and
one exact locally reviewed Scene player. Offline mode reads input files and
checks their hashes. It does not start SteamVR or call an OpenVR API.

Use `single_scene.py --packet <runtime.json> --packet-sha256 <sha256>` for the
offline check. Supplying `--activation <activation.json> --activation-sha256
<sha256>` is the separate live entry point. Approve the exact activation and
runtime packet before running it. Supply the original build and child evidence
and independently compare the installed SteamVR baseline before and after the
run. Keep the supervisor alive until its original Jobs are reconciled.

Use a fresh directory named `openvr-` followed by exactly 32 lowercase
hexadecimal digits. Keep `config/steamvr.vrsettings` and `logs/vrserver.txt`
under that same directory. The sole provider directory must end in `driver`.
The offline check enforces the live inventory reader's path rules.

## Scene contract

The activation binds the runtime packet, this supervisor and `scene_job.py`
by SHA-256. It binds the approved executable, package inventory, build-only
packet, original build Job, editor log, and stage inputs. The package uses
`source`, `sourceDirty`, `inputs`, `editorLog`, and a complete relative
`player` hash map. The build packet supplies the exact editor argv, working
directory and limits. The scope and freshly named evidence directory are
separate. `TEMP` and `TMP` must resolve to existing directories on X.

Select `il2cpp-d3d11`, `mono-d3d12`, `il2cpp-d3d12`, `mono-d3d12-urp` or
`il2cpp-d3d12-urp` in `sceneProfile`. Supply the literal
`playerArgv`, a 32-hex `nonce`, and matching `appKey`. The runtime packet also
binds the executable name and expected generated AppKey. D3D11 uses the API
DLL from the sealed player. D3D12 uses the exact API DLL inside the private
runtime, with identical `runtimeApi` and `proposedSceneApi` pins in the
activation and runtime packet. All profiles require the exact bridge and
private runtime client module observations.

Before player creation the supervisor checks sole unityvrtest admission in
the original live server log and retains the monitor, server and compositor
process identities. Keep the original jobs and process handles through
graceful shutdown. A launch packet or static offline check establishes no
live association. The final log must join the actual Scene PID, executable
path and AppKey. D3D12 association uses a separate authenticated Background
client. The IL2CPP D3D12 profile always requires that client.

## Prepare the IL2CPP D3D12 fixture

Stage with `diagnostics/Unity6OpenVRFixture/Prepare.ps1 -Geometry -Scene
-OfflineHandoff -Il2Cpp -Root <fresh-X-project> -Editor <private-editor>`.
The editor must have Unity 6000.0.64f1 and the Win64 IL2CPP module. Use the
reviewed private Roslyn shutdown helper, X-drive scratch and the passive
owned build Job. Execute `BuildFixture.BuildIl2Cpp` with `-batchmode`,
`-nographics` and `-buildTarget Win64`. Preserve `scriptingBackend` and
`executeMethod` from the stage receipt if repacking managed inputs.

Seal the complete Player inventory with both `GameAssembly.dll` and
`D3D12OpenVRFixture_Data/il2cpp_data/Metadata/global-metadata.dat`. The
executable stays `D3D12OpenVRFixture.exe` so it uses the same exact
`system.generated.d3d12openvrfixture.exe` admission in the native Scene client.
The supervisor checks the loaded `GameAssembly.dll` path and hash in the
original Scene process, then pins the package and module observations for
replay. Use the original activation and Job receipts for this specific build.
The player checks the loaded Windows backend modules at startup. To run the
backend decision test without Unity, use Windows PowerShell from the repo root.

```powershell
$fixture = 'diagnostics/Unity6OpenVRFixture'
Add-Type -Path @("$fixture/FixtureBackend.cs", "$fixture/TestFixtureBackend.cs")
[TestFixtureBackend]::Run()
```

After the live Jobs drain, replay before running the compound compactor:

```powershell
python -B -m diagnostics.Unity6OpenVRFixture.verify_association $audit $pins --live-replay --require-il2cpp
```

The verdict requires independent same-present tags and HUD, app-queue copy
retirement, and compositor sentinel progress. The original package and
loaded module are additional requirements for `scriptingBackend="IL2CPP"`.
Stock OpenVR still reports `consumerRetired=false`. See [the evidence
definition](../../docs/adr/0006-openvr-d3d12-association-and-retirement.md).

## Prepare the Mono or IL2CPP URP D3D12 fixture

Use the same private editor and association staging command with
`-UrpPackageRoot <local-X-package-root>`. The root contains the six local
Unity package directories, each with its `package` subdirectory. Staging
checks their package names and versions and uses the editor's built-in
URP 17.0.4, Core, Shader Graph, and Universal Config. Keep the stage
`pipeline` field when repacking managed inputs.

Use `BuildFixture.BuildUrp` for Mono or add `-Il2Cpp` at stage time and use
`BuildFixture.BuildIl2CppUrp` for IL2CPP. Both require the Null Win64 batch
editor. The editor authors a URP asset and Scene camera. The Scene verifies
the serialized asset is active and requires the authored camera's end-render
callback from the current URP instance at the scored and final sentinel
submissions. A replacement instance must render its own callback even when
it uses the same asset. The
OpenVR stereo test textures still come from the native fixture producer.
The camera receipt establishes the active URP context for the run.

Use the matching URP Scene profile. Replay with `--live-replay --require-urp`
and add `--require-il2cpp` for the AOT player. The original camera receipt
joins the Scene PID and creation time and both submit digests. A missing
or stale camera receipt cannot qualify a URP route.

## Prepare the Mono or IL2CPP HDRP D3D12 fixture

Use `-HdrpPackageRoot <local-X-package-root>` in place of `-UrpPackageRoot`.
The same six local dependencies are combined with the editor's built-in
HDRP, HDRP Config, Core, Shader Graph, and Visual Effect Graph at 17.0.4.
Use `BuildFixture.BuildHdrp` for Mono, or stage with `-Il2Cpp` and use
`BuildFixture.BuildIl2CppHdrp` for IL2CPP. Both use the Null Win64 batch
editor and author `OpenVRHighDefinitionPipeline` in Linear color space.
Retain the original stage, package lock, editor log, and natural Job receipt.

Use `mono-d3d12-hdrp` or `il2cpp-d3d12-hdrp` in the activation. The Scene
samples only the authored camera's end-render callback from the current
HDRP instance at the scored and final sentinel submits. The native fixture
still produces the test textures. The callback witnesses the HDRP context.

Use `--live-replay --require-hdrp` and also `--require-il2cpp` for the AOT
Player. The supervisor binds the exact HDRP profile and `hdrp-pipeline.json`
in its live custody receipt. Replay checks the backend, asset, ordered
camera frames, Scene identity, and both submit digests in addition to the
existing independent association, HUD, and retirement checks. Stock
OpenVR still reports `consumerRetired=false`.

To check camera observation handling offline in Windows PowerShell:

```powershell
$fixture = 'diagnostics/Unity6OpenVRFixture'
Add-Type -Path @("$fixture/SrpCameraObservation.cs", "$fixture/TestSrpCameraObservation.cs")
[TestSrpCameraObservation]::Run()
```

## Capture custody

After original shutdown, retain an independently pinned
`independent-player-disposition.json` in the player audit. It records the true
supervisor exit, writer absence, Scene profile, original player Job/log and
runtime Job/after/handoff hashes, and exact original raw file identities and
SHA-256 hashes in `eyes`. Each `identity` is the list of Windows stat device,
inode, byte length and nanosecond modified time. D3D11 also requires its
pipeline. A successful run also binds the original `runtimeObservationsSha256`.
D3D12 requires the original `sceneSha256` for a captured diagnostic.

Use `scene_capture.py seal <audit> --disposition-sha256 <sha256>` to reduce
the owned captures. Retain the emitted compact SHA before invoking
`scene_capture.py purge` with the same inputs and `--compact-sha256`.
Use `verify-removed` with those pins to verify the exact deletion records.
After an interrupted unlink, resume using the original compact SHA and the
original per-eye intent files. Keep all non-raw evidence. A terminal refusal
can use this cleanup when custody and capture identities are established.

D3D11 calls the existing stereo decoder and retains `mirror-metrics.json`
for the standalone matrix replay. D3D12 distinguishes a submit-only result
from a same-client capture with a positive pre-submit presentation baseline.
The D3D12 capture is diagnostic evidence only. It does not establish
independent compositor association or consumer retirement.

## Finalize an IL2CPP D3D11 run

Run these scripts from this directory with a private X: temporary directory.
Before any live startup, have an independent observer run the snapshot
command below. Use a fresh file outside the player audit. Supply the
canonical installed SteamVR root, not the derived private runtime.

```powershell
python -B scene_finalize.py snapshot $installed $baseline
```

Bind the independently reviewed canonical installation path as
`installedSteamvrRoot`. The supervisor rejects overlap with the private
runtime, repeats the inventory and checks the client digest before startup.
Bind the baseline path and printed digest as `installedSteamvrBaseline` and
`installedSteamvrBaselineSha256` in the reviewed activation. Also bind
`runtimeClientSha256` from the reviewed private packet's checkedCore.client.
The comparison covers relative file names, sizes and modification times,
six core SHA-256 hashes and only the count and total length of Home SAVE
files. It cannot exclude transient writes.

After shutdown and guarded capture cleanup, have the independent observer
take the second snapshot and retain the emitted digest. Pass the original
activation, disposition, compact and postflight digests to the finalizer.

```powershell
python -B scene_finalize.py snapshot $installed "$audit/installed-steamvr-postflight.json"
python -B scene_finalize.py seal $audit $activation `
  --activation-sha256 $activationSha --disposition-sha256 $dispositionSha `
  --compact-sha256 $compactSha --postflight-sha256 $postflightSha
```

Sealing checks the original identities, empty Jobs, removed captures and
matching installed observations across the runtime lifetime. It preserves
the exact SRP stage and lock when applicable and derives runtime.json
from the original logs and process observations. It runs the matrix
verifier before creating receipt.json. Retain its printed digest separately
for [matrix replay](README.md). The Mono D3D12 diagnostic cannot use this
finalizer.

The portable receipt adds six originals to the historical 13 or 15 pins.
Replay compares the installed snapshots across the original Job interval
and joins the handoff, runtime observations, independent disposition and
compact measurements. Historical receipts retain their original scope.

To exercise migration offline on Windows, set `UGEVR_TEST_HISTORY` to an
original audit directory and `UGEVR_TEST_HISTORY_SHA256` to its independently
retained receipt digest. Run from the repository root with X-drive TEMP and TMP.

```powershell
python -B -m unittest discover -s diagnostics/UnityIl2CppOpenVr
```

The test adapts copies in a disposable directory, uses synthetic installation
and cleanup records and checks the CLI plus a swapped baseline refusal.
It does not add matrix evidence.
