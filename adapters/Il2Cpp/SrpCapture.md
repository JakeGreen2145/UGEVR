# Cooperative SRP camera contract

This source is opt-in for an authored IL2CPP player that supplies the two eye
cameras, build evidence, resource registration and native transport. The
offline test uses stand-ins. It has no player startup hook. The Unity 2019
Built-in fixture, Mono package-7 paths and hosted chart remain separate.

## Before subscription

1. Construct `RetainedApi` on the original Unity owner thread with the
   approved build digest and generation. The owner must verify the loaded
   build and match each MethodInfo to its retained implementation. Refuse
   unknown bodies, ambiguous declarations and throwing stubs. A manifest,
   wrapper method, or an assembly version alone cannot supply that evidence.
   The interface deliberately has no permissive default implementation.
2. After pipeline creation, record `SrpCapture.Identify(api)`. Compare the
   result with an independently approved identity for this build. It includes
   effective mode, Unity version, D3D12, effective rendering threading mode,
   the graphics multithreading flag, assembly-qualified live pipeline type
   and selected asset type. Bind package version separately in the build
   evidence because the assembly version may be shared by multiple packages.
   No active pipeline, an unknown pair or a missing event remover blocks
   subscription. Keep Built-in on its own path.
3. Supply dedicated disabled, untargeted cameras with authored poses and
   left-before-right render order. Keep the desktop camera separate. The host
   must exclude extra passes and camera stacking on these cameras. Only one
   owner subscribes to the [begin](https://docs.unity3d.com/2020.3/Documentation/ScriptReference/Rendering.RenderPipelineManager-beginCameraRendering.html)
   and [end](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Rendering.RenderPipelineManager-endCameraRendering.html)
   events. No recursive Camera.Render call is made.

## Frame and retirement

Arm before camera collection and call Finish after the last selected event
in the same frame. Always dispose on abort, missed Finish, ownership loss or
unload. The optional UI observer gets one synchronous end notification per
validated eye. It cannot assume a complete pair until both events and
restoration succeed. Camera target and enabled state are restored before
the synchronous sink receives the pair. A replaced target remains untouched.

The native owner must keep both registrations stable and distinguish every
allocation lifetime. Supply two distinct, created, equal-size, fixed-size
2D linear RGBA8 targets with one slice, mip and sample, plus exact registered
identities. The adapter checks those properties before arming, during camera
callbacks and before use of a borrowed pair. D3D12 must separately
track resource state, stage the copy through Unity and observe its original
fence. An end event does not establish COPY_SOURCE or GPU completion.
A failed Arm before assignment leaves resources with the caller. After
assignment, pre-submit abort restores and detaches the cameras and calls
Aborted with the exact pair. This ends CPU capture ownership. The registration
orders a native render event after the last possible use of either target.
On Unity's submission thread, the event captures the original Unity frame
fence and completion value. Wait for that exact point before acknowledging
Retire, including when just one eye rendered. If reset or detachment makes
the original completion unprovable, retain both allocations.
After Submit begins, even an exception may mean a native event was queued.
Keep the pair and registration alive until the sink verifies both the original
Unity frame fence and completion on the original DIRECT queue, then calls
Retire on the owner thread. A proven discard before native submission still
requires the Unity fence. Acknowledgment remains possible after invalidation
and detach. Registration callbacks cannot reenter retirement or transfer capture
ownership. A throwing callback retains custody and blocks reuse without retry.

With the legacy input manager explicitly compiled in, TryReadSpace samples
one held level. Only missing primary capability permits the equivalent string
overload. A failed invocation never triggers a second read. No input backend
is enabled or changed by this adapter.

## Offline checks

Run `dotnet run -c Release --project tests/Il2CppSrp`. The stand-ins exercise
2020.3 URP and Unity 6 HDRP identities, removal and setter evidence gaps,
optional input fallback, duplicate and stale calls, ordered frames, loss,
observer failure, delayed retirement and sink exceptions. They do not prove
actual Unity compilation, stripped AOT bodies, render timing, pixels, native
transport, or any title. Each requires a separately admitted exact build.
