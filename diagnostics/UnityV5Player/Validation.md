# Controlled v5 player validation (#44)

This standalone diagnostic asks whether one Windows x64 Mono Built-in player on
2019.4.31f1 can deliver a stereo command list through the v5 worker and expose
the correct pixels after the original frame fence completes. No Unity command
queue is requested. There is no VR loader, session, injection or production
activation. The observation step runs a real editor and D3D12 player.

## Offline preparation

From the repository root in Windows PowerShell, use Python 3.11+ and a new
local directory. Keep the preflight hash separately with the checkout SHA.
The optional CheckWarp switch exercises the freshly built DLL in thirteen bounded
CPU WARP processes. It never opens Unity.

~~~powershell
$probe = 'diagnostics\UnityV5Player'
$editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe'
$root = Join-Path $env:TEMP ('v5-player-' + [guid]::NewGuid().ToString('N'))
python -B "$probe\test_observe.py"
if ($LASTEXITCODE) { throw 'Receipt tests failed' }
powershell -NoProfile -ExecutionPolicy Bypass -File "$probe\Prepare.ps1" -Root $root -Editor $editor -CheckWarp
if ($LASTEXITCODE) { throw 'Preflight failed' }
$sha = (Get-FileHash -LiteralPath "$root\preflight.json").Hash
~~~

The script pins the editor revision and three PluginAPI headers, compiles the
guarded plugin and checks the managed references. The WARP cases exercise
successful handoff, wrong eye bytes, reset, an invalid returned fence, a copy
on another thread, cancellation before and during bootstrap, an undrained
copy and a wrong-thread marker. A persistent simulated render thread is
distinct from the issuing thread. Additional checks reject bootstrap on
the issuer, a wrong reserved ID, a copy after seal and duplicate delivery.
The scripts leave this directory intact.

## Authorized validation worker only

Use the trusted fresh project and the same checkout as preparation. Run once.
Stop on any refusal and retain the entire directory, including partial logs and
exit records. Do not edit or reuse a failed project. The editor limit is 240 s
and the player limit is 60 s. The player uses the actual D3D12 adapter.

~~~powershell
python -B "$probe\observe.py" observe $root --editor $editor --preflight-sha256 $sha
if ($LASTEXITCODE) { throw "Preserve refused observation at $root" }
~~~

Replay a completed or refused observation offline at the original path using the saved
hash. Both launch and replay require exactly one case-insensitive match for
the plugin basename in the whole player, at
`UnityV5PlayerProbe_Data/Plugins/x86_64/UgevrV5Player.dll`. Preserve the
editor and player requests, logs and exits, preflight,
build inventory and run receipt. Hashes detect drift against trusted inputs.
They do not authenticate the machine or replace review of both logs.

~~~powershell
python -B "$probe\observe.py" replay $root --preflight-sha256 $sha
~~~

The runner writes the stage outcome in `run.json` even for a nonzero exit
or timeout. Replay recomputes it from the pinned requests, logs and exits.
A failure prints JSON with `status=failed` and still exits 1. Preserve the
whole directory on inventory or hash errors even if no outcome was written.

## Reading evidence

* The DLL pins itself for this disposable process. Load captures the registry.
  Bootstrap, copy and marker all use `GL.IssuePluginEvent`. The initial
  callback must run off the issuing thread before v5 initialization. The copy
  must run once on that same render owner before it can submit. Only the
  reserved event ID can consume the one native ticket and forward the original
  token. A matching ID alone cannot prove API permission.
* Two distinct 13 by 7 linear RGBA8 render textures receive opaque red and
  green `GL.Clear` calls. Restore the active target before issuing the copy. Keep
  their Unity objects alive and unchanged. Descriptor fields are width by
  height, DXGI format (27 typeless or 28 UNORM) and flags (1 render target).
* Poll once per update for at most 120 updates or five seconds including
  bootstrap. The captured pre-submit value must be below the returned value.
  The original fence must reach that value without the removal sentinel.
  Only Ready (take=3) and the original generation allow readback. A private
  DIRECT queue copies both outputs to CPU buffers. Its own fence must reach
  one before mapping. Both eyes must match all 91 RGBA pixels.
* Seal scheduling and allow up to 30 updates or two seconds for a trailing
  render event. Only a marker on the completed bootstrap thread can drain
  the producer and unregister notifications. It unregisters even if GPU work
  remains uncertain. A missing or wrong-thread marker leaves the registration
  intact. The unload export never tries to unregister on Unity's behalf. Release
  Unity textures only on success. On ambiguous work keep leases through
  process exit. The player records the first refusal with the evidence fields.
  Copy errors -1/-2/-3 indicate private fence or device, map or pixel failure.
  -4/-5/-6/-7/-8 indicate invalid poll, producer refusal, identity mismatch,
  private setup or submission failure, or generation change respectively.
* A pass requires the pinned player inventory, zero exits and one matching
  UGEVR_V5 log line. Inspect any graphics warnings. This checks a single copy
  and callback sequence. It does not establish all resource transitions,
  callback quiescence, unload safety, reuse, reset or loss in a real player,
  frame progress during an open XR prediction, or any VR compatibility cell.

## Controlled observation at a0b56b6

The six receipt tests and nine WARP cases passed. Preparation took 7.81 s.
The single observation took 31.54 s, including approximately 23 s between
editor request and exit and 4 s between player request and exit.

The editor exited 0. The Unity 2019.4.31f1 (bd5abf232a62) player started
threaded D3D12 on an RTX 3080 and exited 1 after `Copy refused -5`.
The single copy callback arrived on thread 43608, while bootstrap and the
cleanup marker both ran on thread 43368. Both source descriptors were
13 by 7, DXGI format 27 and flags 1. The guard refused before submission,
so both fence values and both pixel match counts were zero.
`take=5` and `drained=1` record the refusal and successful marker drain.
The player process exited. The retained log contains no independent receipt
from the native unload export.

Evidence is in `X:\v5-a0b56b6`. Both logs, requests, exit records and the
build inventory were retained. Offline replay could not complete because
the player exit gate stopped observation before it wrote run.json.

| Artifact | SHA-256 |
| --- | --- |
| preflight.json | `634ec868c7110044036362fe88a278fdf2bef628ebff0d688aee9dface381b62` |
| UgevrV5Player.dll | `bd0228ea1a75d4315f0c5205408091904da61c26570263389400bef1a39670b0` |
| build.json | `9ca743e844f1381835034a1e6e67b3839ef0bcded17027b46c5c38348cd5d9fe` |
| player.log | `719f0368a892bae9c51d78ccb8e075331fdac6dd177a0b8527327b40dceeda2e` |
| player-exit.json | `fc4eb3b56fa374a174b17ac06b77ada35c39d0479759061402bc77f6dffc1f58` |

The subsequent reader supports read-only recovery of this nonzero exit
without creating a missing receipt. Both supplemental pins are required.
An existing run receipt or a successful exit disallows this recovery mode.

~~~powershell
python -B diagnostics/UnityV5Player/observe.py replay X:\v5-a0b56b6 `
  --preflight-sha256 634ec868c7110044036362fe88a278fdf2bef628ebff0d688aee9dface381b62 `
  --failed-build-sha256 9ca743e844f1381835034a1e6e67b3839ef0bcded17027b46c5c38348cd5d9fe `
  --failed-exit-sha256 fc4eb3b56fa374a174b17ac06b77ada35c39d0479759061402bc77f6dffc1f58
~~~

The earlier probe used GL events for bootstrap and marker, with a command
buffer event only for copy. The next controlled decision is whether the
single GL route yields one owner distinct from the issuer for all three
events, then a valid original fence, both pixel matches and a clean marker.
Stop at the first refusal. A pass only supports this one player copy.

## Controlled GL result at 3459ff8

Ten receipt tests and thirteen WARP cases passed. Preflight took 5.84 s.
One claimed observation took 30.07 s and both processes exited zero.
Bootstrap, copy and cleanup marker ran on thread 65260, distinct from
issuer 45312. One callback arrived with zero invalid deliveries. Both
13 by 7 eyes matched all 91 pixels. The original fence advanced from
536 to the returned value 537 and the private readback fence reached 1.
The marker drained successfully and the player exited. The log has no
independent native unload receipt.

Pinned replay passed from `X:\v5-gl-3459ff8`. That directory retains the
preflight, build inventory, exit receipts, logs, run receipt and replay.
The preflight SHA-256 is
`d8cdefbe183cc1a4b074959c83f2a5d58ef97edc12b52512f6728c3988060a34`.
The plugin SHA-256 is
`eeca6a345c58aec067d170f5ed8c68660a8aaa72e0c2d9354885bac2a4299d2e`.
The build inventory SHA-256 is
`0c0e8360f6eeae2e9d2b852f0de55b89c9d635171ef437a998a64898662cf4ad`.
This qualifies a single copy in the controlled Unity 2019.4.31f1
threaded D3D12 player.
