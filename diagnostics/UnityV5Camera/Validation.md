# Three predicted camera pairs on Unity v5

The reusable V5StereoCamera owns one disabled camera and accepts an injected
IV5StereoTransport. The host supplies a Built-in desktop camera, a tracking origin
and two persistent linear render textures. Call Tick on the issuer until it
reports retirement for each pair. On any exception or stop request, call Stop
on that issuer until acknowledged. Keep the host textures alive and unchanged
until then. A missing acknowledgement requires retaining them. There is at most
one outstanding prediction. Production activation remains off.

This fixture limits its GL event callbacks to three distinct slots so a delayed
event cannot claim the next frame. It uses OpenXRStereo, TrackingOrigin and
CameraCurrentScope with the existing managed prediction layout. The D3D11
scheduler and Unity queue pointer are unused. Scripted OpenXR dispatch drives
the native D3D12 frame and session path. The Unity frame fence gates the staged
lease. Private queue transfer and readback must retire before another pair.

## Offline preflight

Use a clean checkout at the reviewed commit on the primary desktop. Run from
the repository root in PowerShell. Keep the console output and preflight hash
outside the fresh project. Stop at the first failure.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File diagnostics/UnityV5Camera/TestOwner.ps1
python -B diagnostics/UnityV5Camera/test_receipt.py
python -B diagnostics/UnityV5Player/test_observe.py
$probe = 'diagnostics\UnityV5Player'
$editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe'
$root = Join-Path $env:TEMP ('v5-camera-' + [guid]::NewGuid().ToString('N'))
powershell -NoProfile -ExecutionPolicy Bypass -File "$probe\Prepare.ps1" -Root $root -Editor $editor -Camera -CheckWarp
$sha = (Get-FileHash "$root\preflight.json" -Algorithm SHA256).Hash
$sha
```

Require the managed owner pass, 3 camera and 12 existing receipt tests, 8 WARP
passes, and a matching v5-camera preflight digest. WARP uses synthetic chart
pixels. Only the controlled player exercises real Camera.Render and Unity GL
callback ordering.

## Exclusive validator only

After separate authorization and lease claim, use the exact prepared root,
editor and recorded digest. Run observe once. Allow 240 seconds for the editor
and 60 for the player. Keep logs, build inventory, run receipt, replay output
and process cleanup evidence in a new evidence location even on failure.
Do not retry a refused observation.

```powershell
python -B "$probe\observe.py" observe $root --editor $editor --preflight-sha256 $sha --camera
```

Replay is offline and uses the same checkout and recorded digest.

```powershell
python -B "$probe\observe.py" replay $root --preflight-sha256 $sha --camera
```

Require Win64 Mono Built-in D3D12, both exits zero and no residual processes.
Expect three ordered pairs with generation 1, numbers 1 through 3, display times
123456789, 134567900 and 145679011, unchanged revision and device epoch, and
identical managed and native identity. Boot, copy and final marker must share a
thread distinct from the issuer. Callback counts advance from 1 through 3.
Each original fence advances from before to submitted, completes at or above
submitted without a sentinel or regression, and each private readback reaches 1.

The fixed white 0.25 m square at z=1 must cover a 16 by 16 rectangle on opaque
black, rows [24,40). Left and right horizontal centers are (70,58), (62,50),
then (78,66). Require 8192 matched pixels per eye per pair, phase 7 and one
projection per frame. Require final draws=6, restored=1, closed=1 and drained=1.
Report the first divergence. This validates scripted dispatch only.

## Controlled result at bfd3544

The managed owner check, fifteen receipt tests and eight WARP cases
passed. Preflight took 10.91 s. The one claimed D3D12 observation took
33.08 s and both Unity processes exited zero.

Three scripted camera pairs matched all 8192 pixels per eye at display
times 123456789, 134567900 and 145679011. The original fences reached
585, 590 and 596 respectively, and the private readback reached 1 for
each pair. The managed and native prediction identities matched. The
bootstrap, copy and final marker shared thread 56356, distinct from
issuer 37652. The final receipt recorded six draws, restoration,
session closure and drain.

Bound replay passed and the queue recorded completion. Both logs, exits,
build inventory, run receipt, replay and cleanup snapshot are retained at
`X:\v5-camera-bfd3544`.

| Artifact | SHA-256 |
| --- | --- |
| preflight.json | `dfe6a93246a87a5882cbd75f8c970dfb868d732593c4230ee7313059d77ead33` |
| UgevrV5Player.dll | `7ff0084db1e45489c123fd47354abe2acdb70e710a35f656d54e76b74de1fc7f` |
| build.json | `3830083f17117caf4448556d73472be2c2b6f0115a3a187bc4cba14b43694545` |
