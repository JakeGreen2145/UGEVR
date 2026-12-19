# Unity v5 D3D12 render transport

## Host contract

Activation is opt-in. No shared injector, loader, package or controller selects
this route. The offline build below emits two distinct binaries.

* `HostOnly/UgevrV5Transport.dll` contains the host transport, Unity v5 staging,
  private queue transfer and OpenXR D3D12 session. No fixture dispatch, runtime
  discovery or loader import is linked. Keep this file separate from the test project assets.
* `Assets/Plugins/x86_64/UgevrV5Transport.dll` adds the scripted dispatch, counters
  and independent swapchain readback. Only this build is for the controlled run.

For an explicitly enabled host, use the declarations in `src/V5RenderTransport.h`
and the managed sources listed in the transport preparation step. The shared
OpenXRD3D11Handoff file supplies the existing value layout only. All public calls
except GL delivery belong on one non-reentrant Unity issuer thread.

1. Load through Unity's plugin mechanism. Construct `V5RenderTransport(GL.IssuePluginEvent)`,
   call Start once on the Unity issuer and wait for Initialized on later ticks.
   Start binds that thread permanently, even if Unity constructed the managed
   object on a loading thread. UnityPluginLoad only
   captures the registry. The GL bootstrap owns device registration.
2. Allocate two persistent distinct single-sample linear Built-in render textures
   with depth, no mipmaps and a nonzero revision. On the same issuer, the native host
   calls V5Bind once with its dedicated XrInstance, system ID, complete
   D3D12SessionDispatch, both native texture pointers, revision and compatible
   DXGI format. Require return 1. Keep the instance, function providers, texture
   owners and plugin alive until closure. The host must not separately poll that
   instance or submit frames. The session uses a private direct queue.
3. Construct V5StereoCamera with that transport, desktop camera, targets, revision,
   tracking origin and units per meter. Call Tick once per update. A false result
   can mean waiting for READY, a balanced skipped frame, or a pending pair.
   The owner drains up to 16 queued session events per tick. A full batch
   defers prediction until a later tick confirms the queue is empty.
   A true result means the matching projection and private transfer retired.
   Keep the targets exclusively leased. The owner only renders again after
   retirement. The dispatch supplies the actual predicted time, poses and FOVs.
4. On stop, exception, binding change or reset, cease ticking. Retry owner.Stop
   (transport.Stop before owner creation) on the issuer under the host deadline.
   Never reuse or release on a pending result, timeout or exception. Lost delivery,
   unconfirmed signals or failed destruction can require retention until process
   exit. No arbitrary-thread unregister occurs on plugin unload.

One pinned plugin lifecycle supports one session binding and one pair in flight.
Each GL delivery carries an increasing positive signed int scoped to its callback.
The wrapper atomically claims that number and forwards the immutable reserved
Unity ID and producer token. No slot array grows, and scheduling refuses before
wrap. Device reset invalidates the binding. This version does not rebind or
restart within the same process. A blocked host OpenXR call still depends on the
host's runtime returning. The controlled fixture has external process deadlines.

## Offline checks

On the primary desktop use a clean checkout at the reviewed SHA and a fresh root.
Keep the prepared digest and console log outside that project.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File diagnostics/UnityV5Camera/TestOwner.ps1
python -B diagnostics/UnityV5Player/test_observe.py
python -B diagnostics/UnityV5Camera/test_receipt.py
python -B diagnostics/UnityV5Transport/test_receipt.py
$probe = 'diagnostics\UnityV5Player'
$editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe'
$root = Join-Path $env:TEMP ('v5-transport-' + [guid]::NewGuid().ToString('N'))
powershell -NoProfile -ExecutionPolicy Bypass -File "$probe\Prepare.ps1" -Root $root -Editor $editor -Transport -CheckWarp
$sha = (Get-FileHash "$root\preflight.json" -Algorithm SHA256).Hash
$sha
```

Stop at the first refusal. Require the owner pass, 18 receipt tests, the host
import/export check, 20 WARP passes and a matching v5-transport preflight hash.
The native stress case renders 128 pairs. The CLR host crosses the DLL boundary
for 48 pairs and cancels pair 49 before GL delivery. Both use CPU WARP.
Event cases cover visibility followed by LOCAL change, STOPPING or loss, and a full
batch followed by either loss or normal resumption. Faults include interrupted bootstrap, stale delivery, reset, skipped frame,
wrong-thread callbacks, held producer and private fences, invalid completion,
changed revision, swapped eyes and missing host binding.

## R24 scripted focus and restoration

The `WarpOptics` command below also runs `ManagedChecks.exe focus` against
the private CPU WARP dispatch. Frame 1 is focused. Frame 2 remains visible
after focus loss and still renders. In SYNCHRONIZED, frames 3 and 4 have
`shouldRender=false`. Each must balance wait and begin with a zero-layer
end before view location, with no draw, callback or swapchain acquisition.
After VISIBLE and FOCUSED, frame 5 uses callback serial 3 and the original
session, revision and epoch. Replayed serial 2 and its old retirement
identity must fail to advance the new work.

On both sides of suppression the producer fence must advance and an
independent private queue gate must delay retirement. Require 48 verified
stereo pairs through frame 50, desktop camera restoration and shutdown
with the next rendered pair canceled before callback delivery. This
exercises scripted OpenXR visibility and frame pacing only. OS focus,
headset sleep, runtime restart and player behavior remain unverified.

## R09 offline IPD and eye orientation

For the optics regression alone, run this from the repository root on
the primary desktop with the same pinned references. It prepares its own
temporary transport build, runs the existing 20 CPU WARP checks and then
runs four extra CLR processes. No Unity or external runtime is launched.

```powershell
python -B -m unittest diagnostics.UnityV5Transport.test_receipt.WarpOptics
```

The fixture supplies six OpenXR view pairs in order, repeated eight times.
Cant is the outward yaw of each eye relative to the head. The initial
recenter removes the common 20 mm up and 80 mm forward displacement.

| Pair in cycle | IPD (mm) | Cant per eye | Head yaw |
|---|---:|---:|---:|
| 1 | 54 | 0° | 0° |
| 2 | 54 | 7° | 0° |
| 3 | 72 | 7° | 0° |
| 4 | 62 | 4° | 12° |
| 5 | 66 | 10° | −10° |
| 6 | 72 | 0° | 0° |

The two quaternions use opposite signs to exercise shortest-arc averaging.
The CLR host checks each hidden camera's position, forward axis and all
four asymmetric near-plane bounds. It projects three markers at depths
of 0.52, 0.72 and 1.04 metres onto 128×64 targets. WARP clears a 3×3
square around each projected pixel. The private queue's readback compares
all 8,192 pixels per eye to a separate table of expected centers.
The scripted end-frame check also requires the original poses and fields
of view. Require 48 verified pairs, cancellation of pair 49 and clean stop.

The two negative controls remove cant from the projected markers on pair
2 or exchange the eye images on pair 4. Require a pixel mismatch on that
pair and successful drain. These checks exercise the transport and managed
camera owner with a simulated Unity camera surface. Actual Unity rendering,
physical headset IPD adjustment and compositor presentation remain untested.

### R09 four-sample orientation on CPU WARP

Run `python -B -m unittest diagnostics.UnityV5Mono.test_observe.Package`
from the repository root. The Mono harness renders the asymmetric chart
into two typeless four-sample eyes. It checks the Forward camera and
multisample bindings, then counts submissions with both original resources
in eye order and in `RESOLVE_SOURCE`. Both the normal chart and the opposite
one-row eye biases must resolve 48 pairs and cancel frame 49 before submission.

The independent readback must reject two reflected eyes on pair 1 and a
reflected right eye on pair 3, with one and three resolve submissions
respectively. Both cases must restore the camera and drain. The chart fills
all samples of each span alike, so the separate mixed-sample shader check
still tests numerical averaging. This models Unity's texture orientation
offline. The #507 player observation covered single-sample eyes only.

## One authorized observation

Only the exclusive validator after separate authorization and lease claim may run
the following once. Use the prepared root, pinned digest and exact checkout.
Do not start an external compositor. Allow 240 seconds for the editor and 60 for
the player. The scripted player bounds rendering at 1800 updates or 20 seconds
and cleanup at 180 updates or 3 seconds.

```powershell
python -B "$probe\observe.py" observe $root --editor $editor --preflight-sha256 $sha --transport
```

Replay is offline.

```powershell
python -B "$probe\observe.py" replay $root --preflight-sha256 $sha --transport
```

Require Win64 Mono Unity 2019.4.31f1 Built-in D3D12, exits zero, 48 ordered
scripted projections and 96 draws. Times start at 123456789 and increase by
11111111. Both identities must match each time with unchanged generation,
revision and epoch. Boot, copy and final marker must share a render thread
distinct from the issuer. Require increasing original fences, completed private
transfer and readback, 8192 matched pixels per eye every pair, restored desktop,
session closure and drain. The 16 by 16 white square on opaque black occupies
rows [24,40) with horizontal centers cycling (70,58), (62,50), (78,66).
Preserve logs, run, build, exits, replay and zero-residual process cleanup
evidence separately, including on failure. No retries. Report first divergence.

## Controlled transport refusal at ff4e978

The validator rebuilt the preflight from the exact checkout because the
owner stage's source bytes differed in line endings. The fresh stage
passed the managed owner, 18 receipt and 20 WARP checks, including the
host-only import and export check. Preflight took 31.69 s.

One D3D12 scripted player exited 1 in a 41.36 s observation. The first
receipt was Invalid v5 camera transport state unloaded. No pair or native
drain receipt was produced. Bound offline replay reproduced the failure.
The checkout remained clean, no owned process remained, and the queue
recorded failure. The 48-pair transport gate remains unverified.

The original files are retained in X:\v5-transport-ff4e978-validator.

| Artifact | SHA-256 |
| --- | --- |
| preflight.json | 313c9ca1f3d2b94be19e515aa09069cd071d9e90435535f45da0f83f7ea47b30 |
| run.json | c168925836fc3084cae90f3c0074fce4e7ff196a92d2d9e87e20efc35aa69aa1 |
| player.log | 450ad9ee130ccd2d1613f12b668db36d119923f93e8b81f3cdfc8c598d28c149 |
| replay.json | 046e46036a77561589454d2e0006e47e73e5f0c8366c2c4cbfb17a6ae2225a5d |

## Controlled issuer result at 746c820

A fresh exact-checkout preflight passed the managed owner, 18 receipt,
host-only import and export and 20 WARP checks. Preparation took 40.10 s.
One claimed D3D12 observation completed in 36.28 s with both Unity exit
codes zero.

The bound replay verified 48 ordered scripted projections and 96 draws,
matching eye pixels and managed and native identities. The final display
time was 645679006 ns and the final submitted fence 853 was observed
complete. The final receipt confirmed restoration, closure and drain.
No owned process remained, and the queue recorded a pass. The earlier
ff4e978 unloaded-state refusal remains a separate attempt.

Retained evidence is in X:\v5-issuer-746c820-validator.

| Artifact | SHA-256 |
| --- | --- |
| preflight.json | d01e53122baea67d4c4accf56300ba8cd76f1fed75c184c648c6a47222d42ab2 |
| run.json | 585911b3d3055a46b3a04533092c4f063553e8913a08e211a9a644259382f17a |
| player.log | aa841edb5729836f23a05cc8bde4350f7a6ba13d9db9676a8b3a707e01b1714b |
| replay.json | d0f44064e05b5d198ebfa4c755ca92f0f11c6e30dcf2d58f3e2f2dcf4e94b0aa |
