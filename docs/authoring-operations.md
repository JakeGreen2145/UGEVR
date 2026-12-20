# Explicit camera operations

This controlled Mono slice of #50 adds a separate, inactive boundary to the
[object browser](object-authoring.md). Browsing, resolving a saved selector and
previewing an operation grant no permission to execute. There is no startup
hook, UI, persistence, reflection dispatch or search for a camera.
For a saved, typed renderer reference, use the separate
[probe anchor workflow](authoring-references.md).

| Preview | Public Unity signature | Effect and recovery |
| --- | --- | --- |
| `PreviewMask` | `UnityEngine.Camera.cullingMask = System.Int32` | Replace the complete layer mask. Every signed 32-bit bit pattern is valid. Conditional restoration is available after a successful change. |
| `PreviewDepth` | `UnityEngine.Camera.depth = System.Single` | Change render order from the inspected depth to a finite requested depth. Conditional restoration is available after a confirmed change. |
| `PreviewResetProjection` | `void UnityEngine.Camera.ResetProjectionMatrix()` | Discard the custom projection. Irreversible through this boundary. |
| `PreviewResetView` | `void UnityEngine.Camera.ResetWorldToCameraMatrix()` | Discard the custom view matrix and return view calculation to the camera transform. Irreversible through this boundary. The separate projection and camera transform are left alone. |
| `PreviewRestore` | `UnityEngine.Camera.cullingMask = System.Int32` or `UnityEngine.Camera.depth = System.Single` | Restore the earlier value if still owned. No undo of restoration. |

## Trusted host contract

1. On the Unity main thread, create one `AuthoringOperations` per enabled
   browser session. Pass `confirmedMonoApis: true` only for a host-confirmed
   Mono build with the documented APIs available. The default refuses previews. Leave
   stripped, unknown and IL2CPP/AOT configurations disabled.
2. Pass the complete current approved roots and an existing unique camera
   handle to a preview method. Supply an attributable owner (1 to 128 UTF-16
   units) and a nonnegative future frame from the host's monotonic frame clock.
   Preview uses browser validation only. Unsupported targets are refused.
   A view reset also requires a unique GameObject path before preview and at
   execution. A second object at that path invalidates approval even if it
   has no camera.
3. For `Previewed`, present the returned immutable `Command` to the author.
   Show Owner, Target.Selector (scene, literal path and component type), Kind,
   Signature, Mask or ExpectedDepth and Depth when present, `AuthoringOperation.Phase`, Frame, Reversible and
   the effects above. Only after explicit approval call `Approve` with that
   exact object. Use `Cancel` to discard a preview or queued command.
4. From LateUpdate outside camera borrowing, call
   `ExecuteLateUpdate(currentRoots, command, currentFrame)` for the queued
   command. The host supplies the actual phase, thread, scope and frame.
   Early calls and wrong-thread calls leave the queue alone. A late call
   expires it. At the chosen frame the command is consumed before validation
   and Unity access. A second approval returns Duplicate while queued.
   Replays, foreign tokens and cancelled commands return Stale. A new preview
   is a new intent requiring fresh approval.
5. Keep the original Applied edit token for `PreviewRestore`. Repeat the
   presentation, approval and execution steps for cleanup. One session holds
   one pending command and blocks further edits or calls while an edit is owned.
   Cancel pending work and retire the session on opt-out or lifetime changes.
   Discarding a session never writes to Unity and can leave a change in place.

Each result retains the command for attribution. Report Status and any browser
Validation alongside the preview details. Report cleanup separately. A mask
read failure prevents a write. A failed restore read permits a newly approved
attempt. A throwing setter or method returns EffectUnknown because it may
already have acted. There is no automatic retry or rollback. Applied means
the Unity call returned. Unchanged takes no ownership.

Restoration compares the live mask to the exact requested mask before writing
the value captured immediately before the edit. ExternalChange leaves the
current value untouched and retires ownership. Failed target validation during
restoration also retires ownership. Equal-value writes and changes away and
back between checks cannot be detected. The host must coordinate other writers
and retire pooled wrappers as described in the browser contract.

To adjust camera render order, call
`browser.InspectCamera(approvedRoots, handle, out var inspected)`. On
`Complete`, pass that observation and the same handle to
`operations.PreviewDepth(approvedRoots, owner, handle, inspected, requestedDepth, frame)`.
Show the old and new values before asking for approval. Both must be finite.
The depth operation checks the exact camera and unique object path again
at LateUpdate. If the current depth differs from the inspected value, it
returns `ExternalChange` without writing. An equal requested depth takes no
ownership. A successful write must read back the requested value before
the session offers restoration.

For depth restoration, the separately approved command compares the live
value with the last value the edit wrote, then restores the inspected depth.
An external depth change or invalid target retires that ownership. A write
or its verification can fail after taking effect. In that case report
`EffectUnknown` and require a new inspection before any further edit.
Both operations leave other camera properties alone.

## Offline checks

Run `dotnet run --project tests/AuthoringOperations -c Release` and
`dotnet run --project tests/Authoring -c Release`. The controlled camera
records reads, writes and calls, including failures after effects. Rebuild
`src/UnityVRInjector.csproj` with `-c Release -t:Rebuild -p:GameManaged=<directory>`
for each retained Firewatch and Outer Wilds Managed directory. The CoreModule
hashes match the [reference table](spectator.md#offline-evidence). Compilation
checks the signatures. No player, callback scheduling, visible rendering,
physical device or broader engine compatibility is qualified by these checks.

The separate [controlled Unity 2019 player](../diagnostics/UnityCameraSelection/README.md) verified five approved operations over six frames. It restored mask 5, preserved external mask 65 and reset the custom projection only on frame 6. It used a disposable camera. In-game approval and scheduling remain open.

## Cooperative typed fixture call

An explicitly cooperating host may bind one component implementing
`IAuthoringFixtureReceiver` to a new `AuthoringOperations` session.
`PreviewFixtureValue` displays the fixed signature, the integer and Boolean
arguments, the exact component and the intended LateUpdate frame. Approve
that preview before passing it to `ExecuteLateUpdate` on the Unity thread.
It is consumed before the callback. A duplicate, stale target, ambiguous
owner, or component with an unrelated signature cannot invoke anything.

The managed fixture provides the receiver. This API does not discover or
invoke named methods, register a phase callback, or edit arbitrary enabled
flags. No player behavior is established by the fixture.
