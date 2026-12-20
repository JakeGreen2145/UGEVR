# Native D3D12 bridge for a cooperative IL2CPP URP player

The explicit player profile is Unity 6000.0.64f1 Win64 IL2CPP, URP, active
D3D12 and effective MultiThreaded with graphicsMultiThreaded true. The
authored host supplies the retained-build verifier, exact approved live
pipeline identity, dedicated cameras and exclusively leased eye targets.
HDRP and SplitJobs remain unqualified.

## Build and identify the bridge

Run from the repository root on Windows with the exact Unity editor headers,
Visual C++ x64 tools, Windows SDK and .NET SDK installed.

~~~powershell
./scripts/Prepare-UnitySrpD3D12.ps1 -Root build/srp-example
~~~

Use a fresh output directory. The script verifies the three Unity headers,
builds the native DLL, exercises that DLL on WARP, and compiles all three
managed sources against the installed Unity references. The output contains
an Assets subtree and srp-d3d12-package.json with the source, compiler,
reference and asset hashes. Copy the exact Assets subtree into the approved
cooperative build. The authored build must separately bind the URP package
closure, linker preservation, host script, Unity player and resulting AOT
modules. Pass the approved native DLL hash to Enable. Enable checks the DLL
bytes and verifies the loaded image path against the standalone player's
plugin directory.

## Call order

1. Enable with the explicit -ugevr-srp-d3d12 option. Poll Start on the owner
   thread. Startup obtains the configured DIRECT queue and checks its device
   and adapter before binding the SRP camera hooks.
2. Arm two dedicated linear RGBA8 targets before camera collection. Keep
   both allocations stable. The registration reserves native references
   before validation, then confirms the offer immediately before attaching
   either camera target. A validation refusal can cancel only a still-reserved
   offer with no queued event. UnarmedOfferDiscarded records that cancellation.
   A confirmed offer stays in custody after a partial attach.
3. Call Finish at the terminal SRP boundary. To request abort after the
   left eye, latch the intent and call Detach at that same boundary, after
   all writes to either target have been ordered. The right eye may already
   have rendered. The enqueue callback must put the plugin event
   into the original SRP context after those writes and submit that ordered
   stream. A camera end notification alone cannot establish this order.
4. Unity executes the staging command list with tracked COPY_SOURCE states.
   Poll Pump. The configured DIRECT callback reads only private staging
   textures, after the original Unity frame fence reaches the returned
   completion value. Pump returns the packed pixels and binding proof only
   after DIRECT completion. The abort posts an empty ordered Unity command
   list. It waits for the original Unity fence and acknowledges retirement
   with zero DIRECT fence, submission and completion fields. The proof
   joins the operation to a unique offer number and records the values
   observed on the original fences.
5. Maintain the lease until Pump acknowledges retirement. After managed
   detach and retirement, poll Close to deliver the render-thread marker and
   unregister the device callback. Refusal or uncertain submitted work
   keeps the original allocations, handles and plugin image retained.

The WARP tests cover both independent fence delays, exact per-eye pixels,
a pending left-eye write during abort, stale callback delivery, wrong
queue or replaced fence, reset, wrong issuer and close. Reference compilation
checks the API surface. The live acceptance case still needs the pinned URP
context order, actual AOT retention, two independently checked eye images,
restored camera state, and original-fence abort and detach on the same
cooperative player. This interface delivers a private readback witness.
Compositor presentation requires separate evidence.
