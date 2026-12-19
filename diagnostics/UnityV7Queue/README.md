# Unity 6 D3D12 direct queue observation

This disposable Windows x64 Mono player tests one plugin-owned stereo pair on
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
Missing or different engine text fails replay. That exact positive line
remains a proposed acceptance criterion until observed in this player.
The offline x64 guard check measures the sequential layout and rejects
eight incompatible cases. Synthetic logs do not qualify a runtime mode.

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

The second event issues two asymmetric render-target clears, the production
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

Require numeric zero exits throughout, a single accepted V7_QUEUE receipt
with nonzero device, queue, adapter and thread identities, three completed
events before teardown, no device notifications and matching independent
replay. Stop at first discrepancy. Preserve requests, exits, logs, inventory
and replay. Independently reconcile all owned descendants and keep custody
through uncertain cleanup. No other players, registrations, external XR,
games, display changes or injected faults.
