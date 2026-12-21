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

## Scene contract

The activation binds the runtime packet, this supervisor and `scene_job.py`
by SHA-256. It binds the approved executable, package inventory, build-only
packet, original build Job, editor log, and stage inputs. The package uses
`source`, `sourceDirty`, `inputs`, `editorLog`, and a complete relative
`player` hash map. The build packet supplies the exact editor argv, working
directory and limits. The scope and freshly named evidence directory are
separate. `TEMP` and `TMP` must resolve to existing directories on X.

Select `il2cpp-d3d11` or `mono-d3d12` in `sceneProfile`. Supply the literal
`playerArgv`, a 32-hex `nonce`, and matching `appKey`. The runtime packet also
binds the executable name and expected generated AppKey. D3D11 uses the API
DLL from the sealed player. D3D12 uses the exact API DLL inside the private
runtime, with identical `runtimeApi` and `proposedSceneApi` pins in the
activation and runtime packet. Both profiles require the exact bridge and
private runtime client module observations.

Before player creation the supervisor checks sole unityvrtest admission in
the original live server log and retains the monitor, server and compositor
process identities. Keep the original jobs and process handles through
graceful shutdown. A launch packet or static offline check establishes no
live association. The final log must join the actual Scene PID, executable
path and AppKey. This contract has no Background client.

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
