# Desktop pose SDK v1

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

## Remaining integration

Production wiring is pending. The OpenVR candidate is the validated
`StereoOptics.Pose` head in `src/Injector.cs`. The OpenXR candidate is
`OpenXRStereo.Head` in `src/OpenXRBuiltInEyes.cs` after prediction and selection
validation. Each route still needs explicit activation, owner-thread binding,
generation mapping across scene replacement, dispatch outside runtime locks,
report attribution and teardown before releasing client state. The [managed client](managed/README.md) uses explicit host bindings. Its
net35 and net10.0 checks exercise callback rooting, exception translation and
handle expiry against the controlled publisher.

The controlled test covers version, size, capability, phase, thread, pose values,
invalid samples, expiry, replacement, stop and failure. It establishes no live
engine or hardware support. No actions, frame resources, hooks or events are exposed.
