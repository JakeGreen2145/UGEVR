# Desktop pose SDK v1

An [embedded Windows PowerShell example](examples/powershell/README.md)
subscribes to a cooperating owner's existing pose session and detaches.

For authored Unity components, see [head and paired grip subscriptions](tracking/README.md).
The cooperating frame owner supplies both grips alongside the v1 head callback.

For opt-in gameplay control snapshots, see the separate [action SDK and
private host example](examples/actions/README.md). A cooperating player can
[mirror accepted OpenXR events](local/README.md). Pose v1 is unchanged.

This first slice of [#53](https://github.com/JakeGreen2145/UGEVR/issues/53) passes a
single head pose from a controlled frame owner to an explicitly registered native
client. It has no runtime, loader, automatic registration or injector dependency.

## Reproduce

From the repository root in a Visual Studio 2019 x64 Native Tools command prompt,
run `tests\PoseSdk\run.cmd`. The script compiles [the C client](../tests/PoseSdk/client.c)
as a separate object with just the public include directory and its own header.
It then links that object into the C++17 controlled host. Output goes to
`build\PoseSdk`. The success line is `Pose SDK controlled host passed`.

The harness uses optimized x64 MSVC builds, default packing, /W4 /WX and assertions
enabled. /EHs allows the deliberate C++ exception test across a C linkage call.
Keep that setting on the publisher for this guard. /EHsc assumes C calls cannot
throw. Clients must catch their own exceptions and return a nonzero code.

## Contract

- Include `ugevr/pose.h` from `sdk/include`. C++ clients can use
  `ugevr/pose.hpp` for `pose_client` and `read_pose`. The host calls
  `PosePublisher::start` with the client descriptor by reference and copies the
  known prefix. A zero required mask permits discovery in the callback. Request
  `UGEVR_CAP_HEAD_POSE` to require it. Unknown required bits fail before delivery.
  Every versioned structure uses byte size and exact ABI version 1. A larger
  buffer is accepted and only the known prefix is written.
- Construct the publisher on the frame owner thread. Start, publish, stop and
  destroy there. Keep the publisher alive until every active `publish()` call
  returns. Never destroy it inside a callback. Publish once at `UGEVR_PHASE_POSE_READY` after validation, before
  recentering and eye composition. Supply the existing nonzero generation and
  frame, and a converted `RigidPose` in tracking metres (+X right, +Y up, +Z
  forward) with normalized XYZW rotation. No sampling or conversion occurs here.
- Advance generation on replacement. Frames strictly increase within a generation
  and may restart at one in a newer generation. Stop preserves this high water
  mark. A new publisher can start a fresh sequence. Thread and borrow identifiers
  come from one non-wrapping counter in the resident host module. Link the
  publisher once there. No module unloading is supported.
- The API table lives in the host module. Only the synchronous callback can read
  its handle, on the same thread. Read into a caller-owned value initialized with
  size and version. Copies survive return. Old handles expire even if generation
  and frame later match. Nested publication is refused.
- Keep the callback and user data alive through successful stop. On failure,
  the client may release its user token as its last callback operation before
  returning an error. The host never dereferences or reuses that token after
  callback failure. Keep the callback code resident. Stop is idempotent and returns busy during delivery. Schedule a
  retry on the owner after callback return. Success means no callback is in
  flight or queued. Each dispatch returns one fixed report for the registered
  client with generation, frame, elapsed nanoseconds, client code and exception
  flag. A callback failure consumes the frame and clears registration. A refusal
  before dispatch reports status with zero remaining fields. There is no timeout,
  crash isolation or protection against a client that never returns.

## Opt-in OpenVR publication

Build and deploy the managed injector and native bridge together. Set
`EnablePoseHost = true` under `[Extensions]` in the injector configuration
before startup. The default is off. This setting enables a registration
point only. It never discovers, loads or approves a package.

An already trusted in-process client can read `Injector.PoseHost` on the Unity
main thread once the first valid OpenVR head pose arrives. A null host
means unavailable. Compile the [registration example](examples/OpenVrPoseRegistration.cs)
with references to the injector and [managed SDK](managed/README.md).
Call `OpenVrPoseRegistration.Attach(host, consume, out client)` once and
retain the client. Call `client.Stop()` on that thread even after disable
so the managed registration releases its GC handle. Retry Busy after return.
A new host after disable needs a fresh registration. Only one client can
register at a time. Tickets are scoped to that host.

The callback sees tracking metres before recentering or eye composition.
Generation and frame identify the injector pose request, which may never
produce a submitted frame. Loss of tracking produces no new sample.
Callbacks are synchronous and must return promptly. Never unload the client
module. Disable inside a callback defers publisher deletion until return.
An error retires the registration and logs status, client code and frame
identity. The host exposes the last callback duration in nanoseconds.

### Offline verification

From the repository root in PowerShell, run the following in order.

```powershell
./scripts/Test-NativeFrameBridge.ps1
$env:PATH = "$(Resolve-Path build/native-contract);$env:PATH"
dotnet build tests/OpenVrPoseHost -c Release
& ./tests/OpenVrPoseHost/bin/Release/net35/OpenVrPoseHost.exe
dotnet ./tests/OpenVrPoseHost/bin/Release/net10.0/OpenVrPoseHost.dll
```

The checks use synthetic matrices, the shipping bridge DLL and the managed
host source. They cover coordinate conversion, generation replacement,
callback failure, stale stop, reentrant teardown and expired borrows.
Both game reference builds compile the integration. The [controlled Unity Mono player](../diagnostics/UnityPoseHost/README.md) delivered four synthetic poses through the shipping bridge and verified borrow expiry, callback failure and deferred close. Independent client assembly registration was checked separately on the desktop CLR. Actual in-game callback
timing, scene transitions, live game delivery and OpenXR publication remain
unverified. Actions, frame resources, hooks and events remain open.
