# Unity 6 D3D12 direct queue observation

By default this disposable Windows x64 Mono player tests one plugin-owned stereo pair on
the queue returned by the exact Unity v7 table. The installed 6000.0.64f1
PluginAPI declares both v7 and v8. Only the v7 GUID
`4624B0DA41B64AAC:915AABCB9BC3F0D3` is accepted. The installed headers do
not prove player registration or exclusive access. The 2019.4 player
[registry result](../UnityD3D12/README.md) remains scoped to that player.

## Host admission

The original #593 attempt at `f3ca34d` failed before `V7Next`. The editor
exited 0 and the player and observer exited 1. There was no replay or retry.
The x64 player reported 6000.0.64f1, Direct3D 12 and SplitJobs. The retained
boot configuration enabled Graphics Jobs with threading mode 6. The generic
refusal did not record which managed predicate failed. In particular, neither
the multithreading boolean nor the marshaled size can be recovered from it.

The second attempt at `53350d5` also failed. The editor exited 0 with
`V7_BUILD graphicsJobs=False MTRendering=True`. Its generated boot file
still contained `gfx-threading-mode=6` but lacked the earlier
`gfx-enable-gfx-jobs=1`. The observer equated the mode with enabled jobs
and exited 1 before writing a build receipt or requesting a player. There
is a terminal FAILED validation record but no runtime threading observation,
replay or V7 queue receipt for that build.
Both failed attempts retain their original dispositions.

### Configured and effective threading

In 6000.0.64f1 the editor and runtime reference enums identify 6 as
SplitJobs and 2 as Threaded. See Unity's [editor definitions](https://github.com/Unity-Technologies/UnityCsReference/blob/6000.0/Editor/Mono/PlayerSettings.bindings.cs)
and [runtime definitions](https://github.com/Unity-Technologies/UnityCsReference/blob/6000.0/Runtime/Export/Graphics/GraphicsEnums.cs).
The enum values alone do not establish how the player handles a stored
mode when jobs are off. Unity decides the [actual mode](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/SystemInfo-renderingThreadingMode.html)
at startup using the platform and player settings.

Keep the non-development Win64 Mono build. Only the disposable project
sets Graphics Jobs off and multithreaded rendering on. Require one bound
`V7_BUILD graphicsJobs=False MTRendering=True`. Inventory the generated
boot file unchanged. Reject enabled, malformed or duplicate jobs flags.
An absent mode or a single 2 or 6 permits only the runtime check. Never
edit the file. Unity describes [`-force-gfx-mt`](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Rendering.RenderingThreadingMode.MultiThreaded.html)
for development builds on some platforms. This fixture does not use that
switch or enable development profiling.

Before the first `V7Next`, the player requires both
`SystemInfo.graphicsMultiThreaded` true and
`SystemInfo.renderingThreadingMode` MultiThreaded. A SplitJobs result
always refuses, even with a true boolean. The `V7_HOST` row also reports
6000.0.64f1, editor False, Direct3D12, 8-byte pointers and a 64-byte receipt.
On refusal the player prints all seven values and exits 1. Native boot
and bind must independently run off the issuer before queue submission.
Replay additionally requires one engine startup line with
`kGfxThreadingModeThreaded` before the accepted host and queue rows.
Missing or different engine text fails replay.
The offline x64 guard check measures the sequential layout and rejects
eight incompatible cases. Synthetic logs do not qualify a runtime mode.

## Retained #593 acceptance

The third candidate `914a2dd` passed once on Unity 6000.0.64f1, frozen
base `4f735403`, executed with main at `2e55f72`. The unchanged generated
boot file still contained mode 6. The player actually reported
`kGfxThreadingModeThreaded`, the boolean was true and the managed mode
was MultiThreaded. Issuer 54788 differed from render and submission
thread 5564. Configured events 13 and 14 retained the same DIRECT queue.
Each eye matched 91 of 91 pixels, with original retirement and marker,
zero resets and numeric zero editor, player, observer and replay exits.

The first replay preflight stopped before spawning because main had
advanced to `7b85f70`. After review of the three disjoint #606 paths,
one offline replay completed. The player did not run again. Two final
process snapshots found zero owned residuals after reconciling 219
identities. The individual record digest was
`97dd6a911adaa7d13a15054ca66aa8547329f32151bf2599d0cba4fb3b89b01d`.
Use the original revision to replay that profile. This evidence covers
plugin-owned textures only. Neither earlier refusal is reclassified.

## Boundary

The DLL pins itself and stores the registry at load. An unconfigured GL
callback reserves two IDs, registers device notifications and configures
both IDs with queue access Allow, flush command buffers and synchronize
worker threads. Only the two configured callbacks call GetCommandQueue.
The first captures and retains the DIRECT queue and its owning device.
The second rechecks registry, renderer, table, device, LUID, queue and thread
identity before any submission. The issuer must be different. Unity may
combine rendering and submission on one thread. All work is serialized and
each callback is armed once. No command recording state is borrowed.

In the default profile the second configured event issues two asymmetric render-target clears, the production
[stereo transfer](../../src/D3D12Transfer.cpp) into a two-slice texture,
and an ordered readback on that same queue. Every texture belongs to this
fixture. The left red rectangle covers eight pixels at the top, the right
green rectangle covers eighteen at the bottom. All other pixels are opaque
black. The receipt requires 91 exact RGBA8 pixels on each slice.

No queue call is made by the issuer. A submitted transfer is abandoned to
the DLL-local collector only after its signal succeeded. The final readback
fence must complete at exactly one and the collector must be empty before
mapping, followed by resource release and callback removal on the original
render thread. On reset the observation fails, even if the queue pointer
recurs. The original device, queue, fence and resources stay retained for
passive retirement. An ambiguous signal cannot enter the collector because
polling such a transfer may retry a signal. Keep the pinned module and the
unresolved flight alive. No fallback queue, thread takeover or retry.

A pass establishes use of the configured submission callback and observed
ordering for this player only. It cannot independently detect every possible
concurrent host submitter. It gives no permission to use a queue outside
that callback, and no evidence about Unity-owned eye states, the general
plugin's shutdown path, IL2CPP, OpenXR or compositor delivery.

## Retained #612 one-pair acceptance

On `a1811f2` against `40d28ed4`, the separately admitted Mono D3D12
`-Targets` player offered two distinct Unity textures. The same pointers
returned at release. The original frame fence advanced from 591 through
592 to observed completion 593. The queue receipt recorded four events,
zero resets and 91/91 matches. Editor, player, observer and independent
replay exited zero. Two cleanup observations found zero owned processes.
The retained record digest is
`f88d12304005b177cd80f39ac55472615875860b2236b0459316bcf589735042`.
This result covers one pair only. Replay with the original revision.

## Unity target handoff

Pass `-Targets` to the offline preparation command below to bind the new
profile in the preflight. Only that profile adds `-v7-targets` to the player
request. It requires a separate review and grant. Use a fresh disposable project and one pair within the
same 20-second scene bound.

1. After host admission, upload two patterns into distinct Unity-owned
   linear RGBA8, one-mip, single-sample 13 by 7 render textures. The left
   eye has four red columns starting at x=1 and the right has six green
   columns starting at x=6. All other pixels are opaque black. Keep the
   upload and render textures alive and check their target identities on
   every poll. There is no resize, reuse or camera state change.
2. Offer the pair once. After queue binding, a separate callback on the
   original render thread calls v7 `ExecuteCommandList` with two tracked
   states, each COPY_SOURCE before and after. It copies into two private
   textures, explicitly transitioning each from RENDER_TARGET to COPY_DEST
   and back. This callback never reads the command queue.
3. Wait passively for the original Unity frame fence. Require a finite
   value strictly above the prior completion and an observation at or above
   that value. An invalid returned value leaves the lease pinned. Only the
   configured submission callback can consume the staged pair, after
   rechecking the frame fence, device, queue, LUID, thread and notifications.
   Skip the default native clears. Both eyes must match all 91 pixels.
4. Require original DIRECT retirement and an empty collector before the
   marker releases native references. Only then release both render
   textures. Replay requires matching `V7_OFFER` and `V7_TARGETS` identities,
   ordered fence values, confirmed release and four events before the
   marker. Stop on the first divergence. Uncertain work stays retained.

WARP simulates the host on a second independently blocked writer queue.
The test checks the two state declarations, holds each fence in turn and
refuses a foreign staging thread, wrong format, stale callback, replaced
frame fence, reset during staging, swapped queue and reset after submit.
Swapped pixels must fail even with both signals completed. This fixture
cannot supply a compositor writer fence, presentation identity or reuse
acknowledgement. External delivery remains a [separate requirement](../../docs/openxr-final-surface-evidence.md).

## Six-pair replacement proposal

Use only `-Series` in place of `-Targets` during preparation. This binds
`series=true` and a single `-v7-series` argument. Both existing profiles
remain one-shot. The same 20-second deadline covers all six pairs.

* Each new upload carries frame 1 through 6 in red on the left and green
  on the right, with a blue column at (frame + eye ? 5) modulo 13.
  Native readback checks all 91 RGBA pixels per eye for the current frame.
* Preallocate a distinct replacement pair before offering frame 3.
  Keep the original pair through its third marker. Release it there,
  switch on frame 4 and release the second pair after frame 6.
* Keep one registration, original queue and Unity frame fence. Each pair
  has a separate DIRECT flight and completion fence. Re-arm only after
  both retirements, pixel checks, the render marker and issuer receipt.
  Serial-specific handlers reject delayed events, including ID zero.
* Require six ordered offer, series, target and queue rows. Verify stable
  source identities within each generation, disjoint replacement, monotonic
  fence observations, the same device, threads and configured IDs, four
  events before the first marker and three before each later marker.
  Only the third and sixth receipts may report release.

CPU WARP drives the exported series callbacks and independently injects
a previous stage callback and previous-frame pixels on pair two. Both
must fail and drain. Actual Unity reuse and replacement remain unobserved.

## Offline

Use a clean checkout on a Windows x64 development machine with Visual Studio
C++ tools, Windows SDK, Framework csc, Python 3.11+ and the pinned Unity
6000.0.64f1 references. Run the complete offline suite from the checkout
root. It uses a temporary stage, checks both reference sets, exercises
CPU WARP and synthetic replay, and rejects a changed staged DLL.

~~~powershell
python -I -S -B diagnostics/UnityV7Queue/check_offline.py
~~~

For a separately requested retained stage, use the following commands.
They do not launch Unity. Keep logs outside the stage.

~~~powershell
$env:MSBUILDDISABLENODEREUSE = '1'
$env:UseSharedCompilation = 'false'
$probe = 'diagnostics\UnityV7Queue'
$root = Join-Path $env:TEMP ('V7Queue-' + [guid]::NewGuid().ToString('N'))
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$probe\Prepare.ps1" -Root $root
$pin = (Get-FileHash "$root\preflight.json").Hash
python -B "$probe\observe.py" preflight $root --preflight-sha256 $pin
~~~

Stop on any nonzero exit. Require one drained PASS per mode. The positive
case blocks the writer deliberately on WARP and confirms the retired pair
cannot be collected early. The old-queue case replaces the registry queue
while the original is blocked, then allows only passive retirement on the
original fence. Other modes exercise missing configuration, non-DIRECT
queue, swapped queue, stale callback, reset before submission and foreign
submission thread. Registration invokes a notification inline in one case.
Two more cases join a notification thread during configuration or removal.
All three must refuse, including removal after the pixels have matched.
The notification only updates a lock-free counter (two means two or more).
Resource release remains gated on original completion and the render marker.
These controls do not induce a live reset.

### Sustained WARP ownership control

The offline suite also drives 180 consecutive staged copies on one device,
one writer queue and one DIRECT consumer queue. Each pair carries its serial
in the red or green channel plus a moving blue stripe. Check all 32,760
pixels across both slices and refuse the previous serial on every readback.
Check 360 refused offers separately, two per pair. A new target pair is
prepared while the writer is blocked at pairs 60 and
120. Its offer must fail under both the writer and reader delays. Verify
that the original resources remain bound and replace them only after both
fences retire and the collector is empty. The next pair reuses the queues
and advances the original frame fence.

The harness drives the native staging and transfer primitives with a
simulated host. It controls replacement itself. The 180-pair loop does not exercise the
six-pair issuer or demonstrate Unity callback or display behavior.

## Separately authorized exclusive observation

Only a separately assigned validator with an exact grant and exclusive
lease may run the following commands. Bind the preflight digest to the
reviewed bundle. Extract only Project and preflight.json into a fresh root.
Recheck the exact editor, project, source, command lines, resource conflicts
and applicable catalog immediately before use. Unrelated repository work
may continue. Require permission for the
[shared capture helper](../UnityD3D12/observe.py) to terminate its own direct
disposable child on timeout at 240 seconds for the editor or 60 seconds for
the player. Timeout is failure. The scene itself stops issuing after 20
seconds and retains unresolved work. No manual or descendant termination.

~~~powershell
python -B "$probe\observe.py" preflight $root --preflight-sha256 $pin
python -B "$probe\observe.py" observe $root --preflight-sha256 $pin
python -B "$probe\observe.py" replay $root --preflight-sha256 $pin
~~~

Require numeric zero exits throughout, one accepted V7_QUEUE receipt per pair
with nonzero device, queue, adapter and thread identities, three completed
events for the default profile, four for targets or the series counts above, no device notifications and matching independent
replay. Stop at first discrepancy. Preserve requests, exits, logs, inventory
and replay. Independently reconcile all owned descendants and keep custody
through uncertain cleanup. No other players, registrations, external XR,
games, display changes or injected faults.
