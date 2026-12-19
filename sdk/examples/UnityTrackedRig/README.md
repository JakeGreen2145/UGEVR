# Cooperative Unity rig example

[CooperativeRigHost](CooperativeRigHost.cs) is a source example for a
cooperating Unity Mono frame owner. It owns a private [pose publisher](../../../src/OpenVrPoseHost.cs)
and subscribes [AuthoredRig](../../tracking/README.md) through public
managed pose v1. Head data travels through the native v1 callback. The
producer supplies both grips directly to the component from the same
prediction. No Unity XR polling, controller discovery, action-to-pose
conversion or runtime initialization is provided.

## Owner contract

Compile the host with the frame owner sources in [Test.ps1](Test.ps1).
Construction and publication are internal to that assembly. A consumer only
needs the managed component subscription and callback. Use a dedicated host
in a scene that outlives the targets. Adding it does not subscribe or write.
On the Unity owner thread after Awake, pass three approved leaf targets
and a fresh nonzero generation to `Connect`. Keep the returned subscription.
For example, in an explicitly selected consumer,

```csharp
CooperativeRigHost.Subscription ticket;
var result = host.Connect(rig, headTarget, leftTarget, rightTarget, generation,
    sample => {
        RigSnapshot copy;
        if (sample.TryRead(out copy) != PoseStatus.Ok)
            throw new InvalidOperationException("Expired frame");
        if (writesApproved && sample.Apply() != PoseStatus.Ok)
            throw new InvalidOperationException("Expired targets");
    }, out ticket);
```

- Check every status. On success capture the ticket with the source generation,
  increasing frame ID, and all three pre-recenter tracking poses in metres
  (+X right, +Y up, +Z forward). Preserve the capture through any delay.
  Call `host.Publish(ticket, generation, frame, head, leftGrip, rightGrip, worldAnchor, unitsPerMetre)`
  once on the owner. Never substitute the latest ticket for a queued one.
  A native failure after staging seals the subscription.
- Between callbacks, `host.ResetOrigin(ticket, out replacement)` issues a new
  ticket on success. Keep advancing the frame number. The next complete
  sample defines local head position and yaw for all targets.
- Disconnect with `host.Disconnect(ticket)` before unloading. Stop seals
  borrows immediately. During delivery a busy stop finishes after dispatch.
  Wait for retirement before replacing targets. On target loss, disconnect
  the invalid rig. Disable also retires the subscription. Reconnect with
  renewed approval and a strictly greater generation. A stale ticket cannot
  publish, reset or stop its successor.

## Offline reproduction

From an x64 Visual Studio developer prompt with the .NET SDK, net35
references and Unity 2019.4.31f1 reference assemblies, run

```powershell
powershell -NoProfile -File sdk/examples/UnityTrackedRig/Test.ps1
```

Override `-UnityManaged` with the directory containing UnityEngine.dll and
UnityEngine.CoreModule.dll. The script compiles [RigProbe](RigProbe.cs)
against those references without running Unity. It builds only the three
native pose exports under the private test name UGEVR.OpenXR.dll. Never
install that file over a packaged host.

[Offline](Offline.cs) runs [the shared checks](RigChecks.cs) on .NET 3.5
and .NET 10 with the [existing engine stand-ins](../tracking/Engine.cs).
Expect three generation 7 callbacks including reset and subsequent motion,
a destroyed right target with two unchanged survivors, then two generation 8
callbacks on new targets. It also tests stale tickets, stale source generation,
a rejected head after staging, thread ownership and shutdown during dispatch.

The separate Unity entry point is the explicit `RigProbe.RunOnce(log)`
coroutine on an active, dedicated driver with no host already attached.
It creates two successive additive scenes, waits for deferred destruction
and asynchronous unload, and reports `probe complete` only after the
replacement and private host have been destroyed. No player execution,
real Unity event ordering or live device acquisition is established by
the offline suite.
