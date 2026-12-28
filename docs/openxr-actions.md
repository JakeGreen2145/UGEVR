# Controlled OpenXR gameplay input

For the live Mono action route, see [Motion controls and roomscale](motion-controls.md).

The opt-in native owner and managed consumer exercise one paired analog mapping
with scripted dispatch on the existing D3D11 session. See the
[ownership rules](openxr-action-client.md) for focus loss and teardown.
The default renderer requires no action exports or additional polling loop.

## Offline contract

Run the following from a Windows checkout with the C++ toolchain and SDK.

~~~powershell
& ./scripts/Test-OpenXRActions.ps1
~~~

The fixture builds a private DLL with scripted OpenXR entry points and CPU WARP.
It uses no runtime loader or physical controller. The native side checks the
profile suggestions, action spaces and session ordering. It logs one sync per
focused prediction and independently checks view location, projection layer count
and display time. A managed recipient checks copied poses and actual calls to a
recording gamepad through the existing paired mapper. Expected results include
six admissions, six mapped writes and six neutral releases for each handedness.
The deliberately dropped release must end in a refusal with no second queue.

### Independent hand pose checks

Odd prediction ticks move the left hand and even ticks move the right.
The managed contract reads the mapped pair from `OpenXRGameplay.Current`
in both handedness modes. It derives each hand's step from predicted display
time and checks all three coordinates and four quaternion components of
each aim and grip. These are scripted LOCAL transforms in OpenXR coordinates.

The final sequence keeps valid coordinates while removing right-grip
position tracking on frames 32 and 33, then left-aim orientation tracking
on frame 39. Each loss must clear the entire pair once, even when the other
hand is tracked. Projection continues. Frame 34 restores fresh poses with
the button held. Only three subsequent neutral samples allow gamepad
readmission on frame 37. Separate managed checks reject repeated or older
timestamps, a repeated frame with newer time and a previous generation.

This checks a managed mapper recipient. It does not establish delivery
of all four transforms to a public plugin, Unity component or game.

## Integration contract

* Compile OpenXRActions.cpp for the opted-in consumer. After creating the existing
  session and before polling its first state event, pass an owned Actions object
  to AttachInput with the same instance resolver and a synchronous callback.
  Check the return value. Attachment failure retires the session. Late or duplicate
  attempts are refused. Action spaces and the set are released before LOCAL and
  session destruction. SessionStatus separates inputFailure from destroyInput.
* The callback receives a borrowed ActionPair for a focused, renderable prediction.
  Its frame identifies the LOCAL generation, number and predicted display time.
  Both aim and grip are located in that LOCAL space at that time. Stick, primary,
  squeeze and trigger values are current synchronized action states, not historical
  controller samples at the predicted instant. Poses remain in OpenXR coordinates.
  Publication does not imply a subsequent successful compositor submission.
* The callback must be nonthrowing and non-reentrant. Copy the pair synchronously.
  A null pair cancels a previously active stream once. A skipped prediction,
  loss of focus or tracking, inactive action, profile change, or teardown clears
  it. The transition frame of a LOCAL change cannot deliver the old calibration.
  The controlled recipient runs on the same serialized test thread. A future
  Unity adapter must marshal copied values and cancellations to its input thread,
  with exclusive ownership and continued drain servicing on loss and stop.
* OpenXRGameplay adapts the pair to OpenVrDualGamepadDiagnostic using logical
  slots. No OpenVR device index or physical serial is inferred. Three neutral
  observations are required for admission. The left stick moves and the right
  stick looks with a radial deadzone of 0.2. Primary buttons map to South on
  the left and West on the right. Left trigger at 0.8 maps to East, right trigger
  retains analog pressure. Left-handed mode exchanges whole hands including
  aim and grip. Squeeze is exposed without a gameplay binding. Call Cancel on
  invalidation and Drain with monotonic seconds on the same clock until cleanup
  completes. Unconfirmed cleanup blocks further admission.

Both hands must use the same supported profile. Touch uses left X and right A.
Valve Index uses A on both hands. Unknown, missing or mixed profiles cannot
deliver a pair. Actions::State reports the refusal even before first admission.
This check does not establish hardware support, physical device continuity,
real Unity delivery, haptics, remapping, D3D12 input or gameplay qualification.
