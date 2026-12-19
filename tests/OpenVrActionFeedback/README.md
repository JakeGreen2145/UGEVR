# Explicit OpenVR action feedback

This isolated output has no activation hook. Use it only on a serialized session
thread with an already loaded, session-owned action set and two dedicated
vibration outputs. The session supplies the selected paths, handles, controller
indices and serials. It must attest to ownership of that exact selection in
`ownsActions`, revoke it on any manifest, binding, runtime or ownership change,
and supply live gamepad ownership and gameplay context in `current`. Report
device ID zero when ownership is lost. Discard the instance on teardown or
transition. Never reuse a session or source generation. The adapter does not
install a manifest, update action state, initialize OpenVR or fall back to legacy
pulses. Handle resolution alone cannot establish ownership.

Only `FiniteWithoutCancellation` permits submission. Action set and output
names use lowercase ASCII letters, digits, hyphen and underscore. Both outputs
must expose exactly one origin each, matching the selected hand source and
tracked controller. Missing origin support fails closed. Every valid request
rechecks both bindings, roles, connections, serials, input availability and
context. These sequential reads cannot exclude a race after the last check.
Detected loss or a runtime error retires the selection.

The accepted gamepad mapping is left 80 Hz and right 160 Hz, immediate start,
100 ms, finite amplitude greater than zero through one. Success means OpenVR
accepted a request. The adapter schedules no refresh, delayed work or retry.
It refuses replacement on that hand until 100 ms after the call returns.
Keep a single output for the pair and respect this interval across reselection.

IVRInput has no per-request cancellation in the vendored ABI. Stop sends
nothing and returns false during that interval, including after a returned
error. An exception during dispatch leaves that hand uncertain indefinitely.
After the interval, true means no software request remains outstanding.
Loss, disable and disposal cannot recall a submitted pulse. Neither physical
expiry nor a maximum actuator duration is established. Leave the policy
disabled wherever immediate stop, replacement or guaranteed expiry is required.

Build with `dotnet build tests/OpenVrActionFeedback` and run with
`dotnet run --project tests/OpenVrActionFeedback -f net10.0`. The fixture
uses scripted vendored IVRInput and IVRSystem tables and a controlled clock.
It establishes software arguments and refusals only.
