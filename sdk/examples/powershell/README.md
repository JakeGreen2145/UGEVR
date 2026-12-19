# Embedded Windows PowerShell pose consumer

[Observe.ps1](Observe.ps1) is an explicit, trusted in-process consumer for
Windows PowerShell 5.1 and x64 .NET Framework. It accepts an existing
`OpenVrPoseHost` from a cooperating frame owner and subscribes through
[OpenVrPoseRegistration](../OpenVrPoseRegistration.cs) and the
[managed pose SDK](../../managed/README.md). Only the owner publishes.
A missing session returns a Stopped refusal. An occupied session returns
Busy without replacing the active client.

## Use in a cooperating host

Compile the public registration example into the consumer against the
owner assembly and UGEVR.Pose.dll. Run the reviewed script explicitly
on the owner's thread in a trusted runspace with those assemblies loaded.

```powershell
$observer = & ./Observe.ps1 -Session $existingSession
# Return to the owner. After a callback, inspect the copied value.
if ($observer.Calls -gt 0) {
    $snapshot = $observer.Latest
}
# Between publications, before closing the runspace
$status = $observer.Client.Stop()
```

Keep the runspace available on that thread for the entire subscription.
[ExternalHost.cs](ExternalHost.cs) uses `UseCurrentThread` and restores the
previous default runspace. No active pipeline is required while the owner
dispatches. A pose callback runs synchronously. Keep it short, and avoid
dispatching onto another thread. Confirm Ok from stop before disposal.
If busy, retry from the owner after dispatch.

The copied position in tracking metres and XYZW orientation precede
recentering and eye composition. Generation and frame identify the owner's
pose request. A saved value is historical and does not imply tracking is
still available. The example retains a previous borrow only to check that
its read expires before the next callback.

## Reproduce offline

From an x64 Visual Studio developer prompt with Windows PowerShell 5.1,
.NET Framework 4 and the .NET SDK with net35 references, run

```powershell
powershell.exe -NoProfile -File sdk/examples/powershell/Test.ps1
```

The executable embeds the fixed script at build time. It accepts no script
path. The [synthetic owner](../../../tests/LuaBridge/Host/FrameOwner.cs)
and shipping managed host compile into a separate assembly. The private
UnityVRRenderBridge.dll contains only the native pose publisher bindings.
Never install it over a full bridge.

The script matches all pose fields on generation 3 frames 11 and 12 and
generation 4 frame 1. After stop it misses frame 2. An independent client
receives frame 3, a fresh script receives frame 4, and another managed
client receives frame 5 after runspace disposal. The checks include stale
stop and expired reads during later callbacks. Module checks during and
after subscription confirm the private publisher path and absence of the
listed OpenVR and OpenXR modules at those checkpoints.

This demonstrates one existing synthetic session with no runtime startup.
It provides no script sandbox, discovery, automatic activation, cross-process
transport or live Unity or headset validation.
