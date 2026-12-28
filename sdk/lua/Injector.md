# Trusted Lua pose client for the injector

The [managed adapter](LuaPose.cs) registers a native SDK v1 descriptor directly
with the injector's existing OpenVrPoseHost. It consumes validated OpenVR
tracking poses before recentering. It creates no publisher, VR session, loader
or additional source of tracking data.

## Explicit selection

Build with `sdk\lua\build.ps1` as described in [Offline.md](Offline.md). Compile
LuaPose.cs and LuaSettings.cs into an already trusted x64 consumer with references to the matching
injector and [managed pose SDK](../managed/README.md). Supply the matching
`build\LuaPose\UGEVRLuaPose.dll` in a trusted native library location.
The DLL and managed consumer are trusted code separate from the Lua digest.
There is no installer or automatic discovery.

The [injector registration point](../README.md) requires explicit
`[Extensions]` setting `EnablePoseHost = true` before startup. It defaults off.
Wait for a non-null `injector.PoseHost` after valid tracking. Only on an explicit
manual command, pass the selected profile, basename, reviewed bytes and a
separately approved SHA-256 hex string. For example, the repository LF version
of [height.lua](height.lua) has SHA-256
`EAB28413B4927C33CEACCB6275BD95A09787FB5365DECC0C24132914ACCA10F9`.
Line endings count. Obtain the pin from the trusted review of the exact bytes.
Computing the expected digest from arbitrary incoming bytes defeats approval.

```csharp
// In the trusted consumer, on the injector frame owner.
LuaPose selected;
string error;
PoseStatus status = LuaPose.TriggerTrusted(injector.PoseHost, "demo", "height.lua",
    selectedBytes, approvedSha256, out selected, out error);
// On Ok, retain selected as an owner field until explicitly released.
```

Use UGEVR.Examples and UGEVR.Pose. The adapter copies and hashes the same
bounded bytes it loads. Labels are diagnostic names only. Registration must
succeed before Lua runs. No code is read from profiles or paths by the adapter.
The [script contract and limits](Offline.md#script-contract) still apply.

For explicit profile-local values see [the settings example](Settings.md).
TriggerTrusted never opens settings files.

## Observation and teardown

- Call `selected.Read(out generation, out frame, out value, out error)` on the
  owner. Stopped means no sample yet or already released. Ok describes the
  last observation only. Compare generation and frame before using the value.
  The host can close or retire a client without a final callback. Its
  LastCallbackNanoseconds describes the host's latest delivery.
- The first delivery pins the generation. A change, stale borrow or script
  fault fails the callback and the shipping host retires the registration.
  Read returns CallbackFailed, the failing generation/frame and a diagnostic
  including profile, file and source hash. The injector logs status and
  client code. Check start/reload status and error separately for load failures.
- Use `selected.ReloadTrusted(bytes, approvedHash, out replacement, out error)`
  for a deliberate replacement. Keep the old reference until detach succeeds.
  Busy or WrongThread requires a retry on the owner after dispatch. Once detached,
  a rejected replacement leaves the old script off. On success retain replacement.
- Call `selected.Disable()` even after a callback fault or host close. This
  releases the native state after ticketed stop. A stale ticket cannot detach a
  newer client. Release before switching hosts and explicitly select again.
  There is no finalizer. Losing the reference leaks native state. Never unload
  the DLL while registered. Restart to replace native code.

## Controller sessions

A trusted Unity host can register `LuaSessionScript.Execute` with
`injector.RegisterSessionLua` on the Unity thread. Call `Review` with the
trusted profile label, script basename, exact bytes and separately reviewed
SHA-256. The host can review a replacement while the current script is running.
Use `live lua-load` for an empty slot and `live lua-reload` for a running slot.
Pass `--session-dir`, `--expected-run-id` from session status and the lowercase
`--approved-sha256` for the reviewed bytes. `live lua-status` reports the latest
sample status or a bounded script error. `live lua-disable` releases the slot.
The session adapter stops the previous ticket before binding a replacement.
If loading fails, it restores the prior VM and reports the load error together
with any restoration failure. A render-only eye resize invalidates the old
sample and advances the registered session script to the new generation.
Other generation changes still fail closed. Use matching managed and native
adapters for this behavior.

Profile import leaves executable component activation subject to explicit review.

A cooperative authoring host can register its approved root and pointer providers
with `RegisterSessionAuthoring`. `live inspect` returns a bounded summary of the
exact pointed object. A `SessionVisualAttachment` can connect the existing
reviewed attachment resolver and calibration writer. The writer receives the
approved live target and edited offset and can persist it through
`attachment save-calibration` with the reviewed rule and calibration revisions.
Use `live attachment-reload` to stage a reviewed replacement, then confirm any
new live target in the host. A reload can retain approval for the same live target.
`live attachment-save` writes the edited offset and `live attachment-detach`
releases the live target. All operations require the session directory and expected
run ID.

## Controlled verification

In a VS 2019 x64 Native Tools prompt with the .NET 10 SDK and .NET 3.5 runtime,
run from the repository root

```bat
powershell -NoProfile -ExecutionPolicy Bypass -File tests\LuaBridge\run.ps1
```

This builds the independent client, runs the standalone checks and existing
CPU WARP bridge contract, and exercises the shipping UnityVRRenderBridge.dll
from net35 and net10.0. The controlled owner compiles the production managed
host in a separate assembly. Only synthetic head samples enter Publish.
Expect two "Shipping Lua pose adapter passed" lines. This checks the
registration boundary and lifecycle. Unity loading, actual game delivery,
timing under gameplay and OpenXR remain unverified.
