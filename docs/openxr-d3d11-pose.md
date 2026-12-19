# Pose SDK v1 on the packaged OpenXR D3D11 route

Use the matching injector and UGEVR.OpenXR.dll from a Windows x64 Mono
development package built with `-IncludeOpenXRHost`. Follow the standalone
Built-in startup instructions in [the host guide](openxr-d3d11-host.md).
The opt-in package includes the same SDK publisher implementation in the
OpenXR DLL. Its pose bindings require neither UnityVRRenderBridge nor
openvr_api. The standalone native host build still omits these bindings by
default. No additional VR instance, tracking query or device is created.

## Consumer

Set `EnablePoseHost = true` in the injector's `[Extensions]` configuration
before startup. The default is false. This makes a registration point
available to an already trusted in-process consumer. The injector performs
no client discovery or loading. Supply the client separately.

After successful standalone startup, obtain `Injector.PoseHost` on the Unity
thread. The existing OpenVrPoseHost type name, OpenVrPoseRegistration.Attach
example and managed or native SDK v1 descriptor remain unchanged. Register
one client on the frame owner, retain its registration and call Stop on that
thread when finished. Keep callback code resident. A null host is unavailable.

The pose-ready callback runs synchronously after the owner successfully
schedules a stereo pair. Generation and frame are exactly the pair's
prediction identity. No callback is sent for a pending tick, missing prediction,
invalid pair, skipped rendering, failed execution or cancelled pass. Scheduling
does not imply successful compositor submission or display. ABI v1 carries
no predicted display timestamp.

The head is **derived from the two located views** in the prediction's
tracking space. The existing stereo conversion reflects Z into Unity axes,
takes the positional midpoint in metres and normalizes the sum of the
two unit quaternions after hemisphere alignment. The SDK gets the same head
value used for eye composition, before recentering, game scale, tilt or camera
offsets. It is neither a separate VIEW-space locate nor a game camera pose.

## Lifetime

- A tracking-space generation change on the same owner keeps registration.
  Consumers must distinguish generations even when frame numbers repeat.
- Session loss closes the registration point before the old owner's drain.
  A successful replacement exposes a fresh host. Explicitly release the old
  client and reattach to the new host. Terminal failure or disable seals it.
- A callback can read its borrow only on the owner through callback return.
  Copy required values. Nested publication is refused. Stop inside delivery
  returns Busy. Disable seals admission immediately and defers destruction
  and drain until return. Retry client Stop after delivery to release its root.
- A nonzero client code or caught callback exception retires that client and
  logs the generation, frame, status and client code. Stereo can continue.
  Callback duration is available as LastCallbackNanoseconds. Trusted code
  remains responsible for returning promptly and avoiding native faults.

## Evidence limits

The desktop checks use simulated cameras and a synthetic prediction source
with the production native publisher. A separate CPU WARP contract exercises
the native D3D11 scheduler. The optional scripted player is a separate
validation of this route. These checks do not establish physical tracking,
game behavior, IL2CPP SDK delivery, D3D12 support or extension unload safety.
