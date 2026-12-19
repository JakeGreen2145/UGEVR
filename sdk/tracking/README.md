# Authored head and grip targets

[AuthoredRig](AuthoredRig.cs) joins one public [pose v1](../README.md)
head callback with two grip poses from a cooperating frame owner. The v1 ABI
still carries only the head. The producer needs both tracked grips for the
same prediction, frame and tracking generation. Buttons, aim poses and the
action SDK alone cannot supply them. There is no device lookup or XR startup.

The [cooperative Unity example](../examples/UnityTrackedRig/README.md)
owns a private publisher and carries the subscription identity across scene changes.

## Explicit setup

Compile the component with [UGEVR.Pose](../managed/UGEVR.Pose.csproj),
[TrackingMath](../../src/TrackingMath.cs) and [CameraOffset](../../src/CameraOffset.cs)
or reference assemblies that already provide those types. Add the component to
an author-owned root. Select three distinct active leaf transforms parented
directly to that root in the same loaded scene. Reserve these targets for this
writer. Enabling the component alone neither subscribes nor writes.

After Awake, on the Unity frame owner, pass the cooperating publisher's
start and stop delegates and an explicitly approved generation. The component
occupies the publisher's single client slot. Keep the returned binding.

```csharp
AuthoredRig.Binding current;

PoseStatus Connect(PoseClient.StartHost begin, PoseClient.StopHost end, ulong generation)
{
    AuthoredRig.Binding next;
    var result = rig.Subscribe(begin, end, generation, head, left, right, Observe, out next);
    if (result == PoseStatus.Ok) current = next;
    return result;
}

void Observe(AuthoredRig.Borrow frame)
{
    RigSnapshot snapshot;
    if (frame.TryRead(out snapshot) != PoseStatus.Ok) return;
    // An existing consumer can read snapshot.Head, LeftGrip, RightGrip and Recentered.
    if (writesApproved && frame.Apply() != PoseStatus.Ok)
        throw new InvalidOperationException("Target approval expired");
}
```

Stamp the binding **at acquisition**. Keep that reference with queued samples.
Use pre-recenter tracking metres (+X right, +Y up, +Z forward) and unit
quaternions for both hands. Supply the world anchor and positive world units
per metre for this frame. For example, immediately before publishing the head,

```csharp
var l = new GripSample(acquiredBinding, GripSide.Left, generation, frame, leftGrip);
var r = new GripSample(acquiredBinding, GripSide.Right, generation, frame, rightGrip);
var result = acquiredBinding.Stage(l, r, anchor, unitsPerMetre);
```

Check for `Ok`. Stage once per complete pair. A second stage while pending
returns `Busy` and leaves the first pair intact. The next head callback
consumes it even on mismatch. Missing or mismatched data skips the consumer.
Check `LastDelivery` after publication separately from native dispatch success.
If publication is abandoned, stop the binding before another acquisition.
Never restamp a queued pose or substitute the last pose on tracking loss.

## Reset and retirement

- Between callbacks, call `current.Recenter(out next)` and retain `next` only
  on success. This retires the previous binding and queued pair. The next
  complete frame captures head position and yaw once for all three targets.
  Only that snapshot reports `Recentered`. The reset is local to the binding
  and leaves the runtime origin alone. Composition preserves anchor tilt.
- A snapshot is a world-space value copy. The borrow permits one explicit
  apply on the owner thread during the callback. Applied world transforms
  persist on stop. A throwing setter triggers best-effort rollback of attempted
  writes and retires the subscription. A callback exception stops delivery.
- Call `rig.Stop()` on the owner thread before destruction, scene changes or
  rebinding. Disable and destroy also request stop. Stop seals delivery first.
  If busy, retain the owner and retry after dispatch until confirmed. Never
  unload the host with outstanding callbacks. A changed generation or lost
  target invalidates the binding. Stop and subscribe again with fresh approval,
  even if the scene handle repeats. Frames must advance within a generation.

## Offline checks

From a Windows x64 Visual Studio developer shell with the managed SDK
prerequisites, run `powershell -NoProfile -File sdk/examples/tracking/run.ps1`.
Optional `-UnityManaged` takes the directory containing UnityEngine.dll and
UnityEngine.CoreModule.dll for a separate reference-only compilation.

The [example](../examples/tracking/Program.cs) runs against the native v1
publisher with synthetic grips and [Unity stand-ins](../examples/tracking/Engine.cs)
on .NET 3.5 and .NET 10. It checks distinct world positions and rotations,
reset, same-handle scene replacement, stale samples, callback expiry, failed
writes and delayed stop. This does not establish Unity player lifecycle ordering,
live hand acquisition, hardware tracking or compatibility with Unity XR polling.
