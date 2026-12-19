# Unity v5 GL events with a scripted OpenXR prediction (#44)

This opt-in fixture builds the GL player with a managed prediction identity,
the v5 producer, StagedD3D12OpenXR and a scripted dispatch in one process.
The exclusive validator owns the single real Unity observation. The script
creates a local two-slice image and uses the session's private DIRECT queue.
Unity orders the input copy through v5 ExecuteCommandList. The fixture
requires neither a Unity queue pointer nor a VR runtime.

## Offline preparation

Use the reviewed commit on the primary Windows desktop and a fresh directory.
Record the checkout SHA, preflight digest, output and timings separately.

~~~powershell
$probe = 'diagnostics\UnityV5Player'
$editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe'
$root = Join-Path $env:TEMP ('scripted-v5-' + [guid]::NewGuid().ToString('N'))
python -B "$probe\test_observe.py"
if ($LASTEXITCODE) { throw 'Receipt checks failed' }
powershell -NoProfile -ExecutionPolicy Bypass -File "$probe\Prepare.ps1" -Root $root -Editor $editor -ScriptedXR -CheckWarp
if ($LASTEXITCODE) { throw 'Preflight failed' }
$sha = (Get-FileHash -LiteralPath "$root\preflight.json").Hash
~~~

Expect 18 CPU WARP passes and a v5-scripted preflight. The extra managed
source is part of the hashed project. A plain GL pass cannot satisfy this
profile. The tests include a withheld frame fence, late cancellation, reset,
uncertain submission, split threads, wrong pixels and changes to each of the
five identity fields.

## One authorized observation

Only the exclusive validator may execute the following command after queue
authorization and verification of the private fixture. Use the saved hash.
The editor limit is 240 seconds and the player limit is 60 seconds. Allow
about 45 seconds for a typical observation. Stop at the first refusal.

~~~powershell
python -B "$probe\observe.py" observe $root --editor $editor --preflight-sha256 $sha --scripted-xr
if ($LASTEXITCODE) { throw "Retain refused observation at $root" }
~~~

Retain the complete directory, requests, exits, both logs, preflight,
inventory, run record and the output JSON. Replay at the original path.

~~~powershell
python -B "$probe\observe.py" replay $root --preflight-sha256 $sha --scripted-xr
~~~

## Decision

* Require Windows x64 Mono Built-in 2019.4.31f1, D3D12 and the pinned player
  DLL. Bootstrap, copy and marker must share one render thread distinct from
  the issuer. Check a single valid callback and both original descriptors.
* Prediction opens before the two GL clears. The managed caller returns the
  original generation, frame number, display time, texture revision and v5
  epoch on each poll. Revision combines the two ordered Unity instance IDs.
  The fixture creates each texture once and holds both until cleanup. This
  identity depends on exclusive use without recreation.
* Require before < submitted <= completed below the removal sentinel. Only
  Ready permits image acquisition. At release, read both restored array slices
  on the private binding queue. Require fence 1 and 91 opaque red pixels in
  slice zero, 91 opaque green pixels in slice one. The scripted end checks
  original display time, per-eye views, projection bounds and array indices.
* The passing record includes xr=scripted, generation 1, number 1, time
  123456789, the same nonzero revision and epoch in both identities, phase 7,
  projection 1, closed 1, drained 1 and both process exits zero. Phase 8 is an
  empty end on cancellation. Keep the first refusal and cleanup fields.
* The existing 120-update or five-second bound covers bootstrap through
  readback. Seal cancels an outstanding prediction. The matching marker
  unregisters and attempts producer drain. Cleanup may retry for 30 updates
  or two seconds. Unresolved leases stay pinned through process exit.
  Scripted dispatch cannot establish compositor behavior, real XR frame timing,
  headset support or independent native unload.

## Controlled result at e105951

Twelve receipt tests and eighteen WARP cases passed. Preflight took
10.51 s. The single claimed Unity 2019.4.31f1 D3D12 observation took
31.81 s and both processes exited zero.

Bootstrap, copy and cleanup marker ran on thread 9464, distinct from
issuer 64876. One valid callback retained the managed and native
prediction identity through the original fence, which advanced from
590 to the returned 591. The private readback fence reached 1 and
both eyes matched all 91 pixels. The scripted dispatch accepted the
projection at display time 123456789, then closed and drained.

The pinned replay passed and the queue recorded completion. Evidence is
retained in `X:\v5-xr-e105951`, including the bound logs, requests, exit
receipts, replay and cleanup snapshot.

| Artifact | SHA-256 |
| --- | --- |
| preflight.json | `7ecde94baf7eb30543626e49655bfe7e780c600bb1966e8829904e033d351bd4` |
| UgevrV5Player.dll | `dd5a9c32426da7f2527f8c3f776e28188d87f1c3b483469d22194ef8801af090` |
| build.json | `3c8b87c9a32a07403d25618faaf4e0ab0ee113eb53ce571159e1e7126e54171c` |
